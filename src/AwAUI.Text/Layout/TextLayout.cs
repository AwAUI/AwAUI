using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Unicode;

namespace AwAUI.Text;

/// <summary>
/// 段落排版结果（design/19「段落布局」）。由 <see cref="ParagraphBuilder.Build"/> 创建：此时已完成分段（双向层级、文字、样式、字体回退）、
/// 整形（词级缓存）与断行机会的计算；<see cref="Layout"/> 只做断行、行内重排、对齐与截断，可用不同宽度反复调用而不重新整形。
/// <para>
/// 文本偏移一律是 UTF-16 索引（相对于构建时追加的文本），返回的位置落在字素簇边界上。坐标为逻辑像素，原点在布局盒左上角。
/// 布局（<see cref="Layout"/>）在 UI 线程进行；完成后的对象可在其他线程只读使用（绘制、命中测试）。
/// </para>
/// </summary>
public sealed partial class TextLayout
{
    const char Zwsp = '\u200B';
    const float Epsilon = 1e-3f;

    [Flags]
    enum CharFlags : byte
    {
        None = 0,
        /// <summary>被空白折叠移除（工作文本中替换为 ZWSP，零宽、不绘制）。</summary>
        Removed = 1,
        Placeholder = 2,
    }

    [Flags]
    enum UnitFlags : byte
    {
        None = 0,
        /// <summary>零宽且不加字距：折叠掉的空白、控制字符、强制换行符。</summary>
        Removed = 1,
        /// <summary>以强制换行符结束。</summary>
        HardBreak = 2,
        /// <summary>词分隔符（加词间距，两端对齐的扩展点）。</summary>
        Space = 4,
        /// <summary>位于行尾时悬挂（不计入行宽）。</summary>
        Hang = 8,
        Placeholder = 16,
        /// <summary>东亚宽字符（两端对齐时字符之间也可扩展）。</summary>
        Cjk = 32,
        /// <summary>单元结束处存在断行机会（可选或强制），直接内联在单元标志中以省去整段 byte[] _breaks 堆分配。</summary>
        BreakAfter = 64,
        /// <summary>单元结束处为强制断点（breaks == 2）。</summary>
        MandatoryBreakAfter = 128,
    }

    sealed class StyleInfo
    {
        public TextStyle Style = null!;
        public FontQuery Query;
        public FontFace Primary = null!;
        public FontVariation PrimaryVariation;
        public Paint Paint;
        public float Size;
        public float LetterSpacing;
        public float WordSpacing;
        public LineHeight LineHeight;
        public FontFeature[]? Features;
    }

    struct Item
    {
        public int Start, End;
        public byte Level;
        public Script Script;
        public int Style;
        public FontFace? Face;
        public FontVariation Variation;
        public GlyphRunFlags Synthetic;
        public int Placeholder;     // -1：文本
        public float Above, Below;  // 含半行距
    }

    struct Piece
    {
        public int Start, End, Item;
        public ShapedRun? Run;
    }

    struct Unit
    {
        public int Start, End, Piece, GlyphStart;
        public float Advance;
        public ushort GlyphCount;
        public UnitFlags Flags;
    }

    struct Segment
    {
        public int UnitStart, UnitEnd, HangStart;
        public float Width, Hang;
        public bool Mandatory;
    }

    readonly TextEngine _engine;
    ParagraphStyle _style;
    string? _source;
    int _sourceLength;
    char[]? _fastTextChars;
    object _text;                              // string 或 char[]：未改写时直接共享 _source 引用
    object _shapeText;                         // string 或 char[]：无替换时直接共享 _text 同一引用

    string SourceString => _source ??= (_fastTextChars is not null ? new string(_fastTextChars, 0, _sourceLength) : "");
    ReadOnlySpan<char> SourceSpan => _source is not null ? _source.AsSpan() : (_fastTextChars is not null ? _fastTextChars.AsSpan(0, _sourceLength) : ReadOnlySpan<char>.Empty);
    readonly byte[]? _levels;                  // 纯 LTR 段落保持 null（零分配，读取等价全 0）
    StyleInfo[] _styles;
    StyleInfo _strutStyle;
    float _strutAbove, _strutBelow, _strutXHeight;
    static readonly Piece[] s_singleDirectPiece = { new Piece { Start = 0, End = 0, Item = 0, Run = null } };

    Item[] _items;
    Piece[] _pieces;
    ushort[]? _directGlyphs;                   // 纯安全单样式可打印 ASCII 快路径：1:1 字形表（省去词级 ShapedRun 与 Piece[] 分配）
    bool _directGlyphsShared;                  // 若 _directGlyphs 已被不可变 GlyphRun 直接引用则置 true，避免后续原地改写破坏已录制 DisplayList
    bool _directGlyphsHasSkipped;              // _directGlyphs 对应的 _units 中是否存在空白折叠产生的 GlyphCount == 0 单元
    Unit[] _units;
    int _unitCount;
    readonly int[]? _unitOfChar;               // 单 UTF-16 码元成簇（ASCII / 拉丁 / CJK BMP）时保持 null，恒等映射 c => c
    Segment[] _segments;
    int _segmentCount;
    /// <summary>单段文本的基础方向（0=LTR，1=RTL）；多段文本见 <see cref="RichData.ParaStarts"/>。</summary>
    byte _singleParaLevel;
    bool _isShared;
    PaintData? _reusableFastPaintData;

    /// <summary>标记本布局已被跨段落共享或派生克隆（禁止原地改写复用）。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool IsShared => _isShared;

    /// <summary>将本布局标记为共享只读模板。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void MarkShared()
    {
        if (_pendingLiveText) Layout(_maxWidth);
        _isShared = true;
    }

    /// <summary>富文本/多段落/行内盒/占位盒状态按需分配：普通单段纯文本为 null（每段省 64 B）。</summary>
    sealed class RichData
    {
        public StyleSpan[] Spans = Array.Empty<StyleSpan>();
        public PlaceholderRun[] Placeholders = Array.Empty<PlaceholderRun>();
        public InlineBoxRun[] Boxes = Array.Empty<InlineBoxRun>();
        public EdgeMark[] EdgeMarks = Array.Empty<EdgeMark>();
        public int[]? BoxMarks;
        public float[]? EdgeBefore;
        public float[]? EdgeAfter;
        public int[]? ParaStarts;
        public byte[]? ParaLevels;

        public RichData Clone() => new()
        {
            Spans = Spans,
            Placeholders = Placeholders,
            Boxes = Boxes,
            EdgeMarks = EdgeMarks,
            BoxMarks = BoxMarks,
            EdgeBefore = EdgeBefore,
            EdgeAfter = EdgeAfter,
            ParaStarts = ParaStarts,
            ParaLevels = ParaLevels,
        };
    }

    RichData? _rich;
    RichData EnsureRich() => _rich ??= new RichData();

    StyleSpan[] _spanList
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich is { } r ? r.Spans : Array.Empty<StyleSpan>();
    }

    PlaceholderRun[] _placeholders
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich is { } r ? r.Placeholders : Array.Empty<PlaceholderRun>();
    }

    InlineBoxRun[] _boxes
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich is { } r ? r.Boxes : Array.Empty<InlineBoxRun>();
    }

    EdgeMark[] _edgeMarks
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich is { } r ? r.EdgeMarks : Array.Empty<EdgeMark>();
    }

    float[]? _edgeBefore
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich?.EdgeBefore;
    }

    float[]? _edgeAfter
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rich?.EdgeAfter;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ReadOnlySpan<char> TextSpanOf(object textOrChars) => textOrChars switch
    {
        string str => str.AsSpan(),
        char[] arr => arr.AsSpan(0, _sourceLength),
        _ => ReadOnlySpan<char>.Empty,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ReadOnlyMemory<char> TextMemoryOf(object textOrChars) => textOrChars switch
    {
        string str => str.AsMemory(),
        char[] arr => new ReadOnlyMemory<char>(arr, 0, _sourceLength),
        _ => ReadOnlyMemory<char>.Empty,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    byte LevelAt(int index) => _levels is null ? (byte)0 : _levels[index];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int UnitOfChar(int index) => _unitOfChar is null ? index : _unitOfChar[index];

    internal TextLayout(TextEngine engine, ParagraphStyle style, string text, StyleSpan[] spans, PlaceholderRun[] placeholders,
        InlineBoxRun[]? boxes = null)
    {
        _engine = engine;
        _style = style;
        _source = text;
        _sourceLength = text.Length;
        boxes ??= Array.Empty<InlineBoxRun>();
        if (spans.Length > 0 || placeholders.Length > 0 || boxes.Length > 0)
        {
            _rich = new RichData
            {
                Spans = spans,
                Placeholders = placeholders,
                Boxes = boxes,
            };
        }
        int n = text.Length;

        // 单样式可打印安全 ASCII 零临时缓冲快路径（高频数字单元格、短标签、状态徽章）：
        // 跳过 BuildScratch 租借清零、UAX #29/#14/#9 扫描与词级 ShapedRun/ShapeCache 分配，直接一步产出字形与字素单元。
        if (n > 0 && placeholders.Length == 0 && boxes.Length == 0
            && (spans.Length == 0 || (spans.Length == 1 && spans[0].Start == 0 && spans[0].End == n))
            && style.Direction != ParagraphDirection.RightToLeft
            && style.WordBreak == WordBreak.Normal
            && style.WhiteSpace != WhiteSpace.BreakSpaces
            && ReferenceEquals(engine.Shaper, OpenTypeShaper.Instance))
        {
            StyleInfo strutFast;
            StyleInfo[] stylesFast;
            if (spans.Length == 0 || ReferenceEquals(spans[0].Style, style.TextStyle))
                (strutFast, stylesFast) = SharedStyles(style.TextStyle);
            else
            {
                strutFast = SharedStyles(style.TextStyle).Info;
                stylesFast = SharedStyles(spans[0].Style).Array;
            }
            var info0 = stylesFast[0];
            if (info0.Style.TextTransform == TextTransform.None
                && (info0.Features is null || info0.Features.Length == 0 || ReferenceEquals(info0.Features, s_noOptionalLigatures))
                && info0.PrimaryVariation.IsDefault)
            {
                var otFace = info0.Primary as OpenType.OpenTypeFace;
                Item[]? fastItems = null;
                Unit[]? fastUnits = null;
                Segment[]? fastSegments = null;
                ushort[]? fastDirectGlyphs = null;
                if (otFace is not null
                    && TryPopulateFastSingleAscii(style, text, otFace, info0, strutFast,
                        ref fastItems, ref fastUnits, out int fastUnitCount, ref fastSegments, out int fastSegCount,
                        ref fastDirectGlyphs, canReuseDirectGlyphs: false, out float fastAbove, out float fastBelow, out float fastXHeight))
                {
                    _strutStyle = strutFast;
                    _styles = stylesFast;
                    _strutAbove = fastAbove;
                    _strutBelow = fastBelow;
                    _strutXHeight = fastXHeight;
                    _text = text;
                    _shapeText = text;
                    _levels = null;
                    _unitOfChar = null;
                    _singleParaLevel = 0;
                    _items = fastItems!;
                    _pieces = s_singleDirectPiece;
                    _directGlyphs = fastDirectGlyphs;
                    _units = fastUnits!;
                    _unitCount = fastUnitCount;
                    _segments = fastSegments!;
                    _segmentCount = fastSegCount;
                    return;
                }
            }
        }

        char[]? mutableText = null;

        // 构造期间的临时缓冲（字符样式下标、字符标志、字素边界、分段与片段列表）借自线程内的复用实例，见 BuildScratch
        var scratch = BuildScratch.Rent();
        try
        {
            // 样式表（按对象引用去重）。绝大多数段落只有一个样式：此时跳过字典与列表，避免每段的固定开销，各字符的样式下标都是 0
            // （缓冲已清零，不必逐字符填写）；单样式段落的样式信息与样式表数组在线程内按（文本样式, 行高, 主字型）共享，见 SharedStyles
            var charStyle = BuildScratch.Take(ref scratch.CharStyle, n);
            if (spans.Length == 0 || (spans.Length == 1 && ReferenceEquals(spans[0].Style, style.TextStyle)))
                (_strutStyle, _styles) = SharedStyles(style.TextStyle);
            else if (spans.Length == 1)
            {
                _strutStyle = SharedStyles(style.TextStyle).Info;
                _styles = SharedStyles(spans[0].Style).Array;
            }
            else
            {
                _strutStyle = CreateStyleInfo(style.TextStyle);
                var spanStyles = new int[spans.Length];
                var styleIndex = new Dictionary<TextStyle, int>(spans.Length, ReferenceEqualityComparer.Instance);
                var styles = new List<StyleInfo>(spans.Length);
                for (int i = 0; i < spans.Length; i++)
                {
                    if (!styleIndex.TryGetValue(spans[i].Style, out int idx))
                    {
                        idx = styles.Count;
                        styles.Add(ReferenceEquals(spans[i].Style, style.TextStyle) ? _strutStyle : CreateStyleInfo(spans[i].Style));
                        styleIndex.Add(spans[i].Style, idx);
                    }
                    spanStyles[i] = idx;
                }
                _styles = styles.ToArray();
                for (int i = 0; i < spans.Length; i++)
                    for (int j = spans[i].Start; j < spans[i].End; j++) charStyle[j] = spanStyles[i];
            }

            ComputeVerticalMetrics(_strutStyle, _strutStyle.Primary, _strutStyle.PrimaryVariation, out _strutAbove, out _strutBelow);
            var strutMetrics = OpenType.OpenTypeFace.MetricsFor(_strutStyle.Primary, _strutStyle.PrimaryVariation);
            _strutXHeight = strutMetrics.XHeight * strutMetrics.GetScale(_strutStyle.Size);

            var flags = BuildScratch.Take(ref scratch.Flags, n);
            foreach (var p in placeholders) flags[p.Offset] |= CharFlags.Placeholder;

            ApplyTextTransform(text, ref mutableText, charStyle, flags);
            ProcessWhiteSpace(text, ref mutableText, flags);
            _text = (object?)mutableText ?? text;

            var graphemes = ComputeGraphemes(scratch);
            var breaks = ComputeBreaks(graphemes, flags, scratch);
            _levels = ResolveBidi(out var paraStarts, out var paraLevels, out _singleParaLevel);
            if (paraStarts is not null)
            {
                var r = EnsureRich();
                r.ParaStarts = paraStarts;
                r.ParaLevels = paraLevels;
            }
            _shapeText = BuildShapeText(flags);
            _items = Itemize(graphemes, charStyle, flags, scratch.Items);
            _unitOfChar = graphemes.Length == n + 1 ? null : new int[n];
            BuildPiecesAndUnits(graphemes, breaks, scratch.Pieces, out _pieces, out _units);
            _unitCount = _units.Length;
            if (boxes.Length > 0)
            {
                AnchorInlineBoxEdges(out var edgeMarks, out var edgeBefore, out var edgeAfter);
                var r = EnsureRich();
                r.EdgeMarks = edgeMarks;
                r.EdgeBefore = edgeBefore;
                r.EdgeAfter = edgeAfter;
            }
            _segments = BuildSegments();
            _segmentCount = _segments.Length;
        }
        finally
        {
            BuildScratch.Return(scratch);
        }
    }

    /// <summary>
    /// 构造期间的临时缓冲（每线程一份）：字符样式下标、字符标志、字素边界、原始断点，以及分段 / 整形片段的列表只在构造函数内使用，
    /// 原来每个段落各分配一次，在短段落（列表中的一行文字）的固定开销中占很大比例。借出时线程内的槽位置空，嵌套构造（不会发生，
    /// 仍按防御处理）时另建一份；超过 <see cref="MaxRetainedLength"/> 的缓冲不归还，避免一个超长段落之后长期占用内存。
    /// </summary>
    sealed class BuildScratch
    {
        const int MaxRetainedLength = 4096;

        public int[] CharStyle = Array.Empty<int>();
        public CharFlags[] Flags = Array.Empty<CharFlags>();
        public int[] Graphemes = Array.Empty<int>();
        public byte[] RawBreaks = Array.Empty<byte>();
        public byte[] Breaks = Array.Empty<byte>();
        public readonly List<Item> Items = new();
        public readonly List<Piece> Pieces = new();

        [ThreadStatic] static BuildScratch? t_instance;

        public static BuildScratch Rent()
        {
            var s = t_instance ?? new BuildScratch();
            t_instance = null;
            return s;
        }

        public static void Return(BuildScratch s)
        {
            // List.Clear 对含引用的元素清零（不让缓冲引用字型与整形结果）
            s.Items.Clear();
            s.Pieces.Clear();
            if (s.CharStyle.Length > MaxRetainedLength || s.Graphemes.Length > MaxRetainedLength
                || s.Breaks.Length > MaxRetainedLength
                || s.Items.Capacity > MaxRetainedLength || s.Pieces.Capacity > MaxRetainedLength)
                return;
            t_instance = s;
        }

        /// <summary>长度为 <paramref name="length"/> 的清零缓冲（与新建的数组相同）。</summary>
        public static Span<T> Take<T>(ref T[] buffer, int length)
        {
            if (buffer.Length < length) buffer = new T[Math.Max(length, Math.Min(MaxRetainedLength, buffer.Length * 2))];
            var span = buffer.AsSpan(0, length);
            span.Clear();
            return span;
        }
    }

    /// <summary>
    /// 单样式段落的样式信息（字体匹配结果、画笔、间距与特性）与只含它的样式表数组：同一文本样式在同一行高与主字型下内容完全相同、
    /// 构造之后不再修改，所以在线程内按引用共享（列表中成百上千行文字原来各持有一份样式信息、画笔与画刷）。
    /// 主字型每次仍按字体管理器重新匹配并参与比较：字体集合变化后匹配结果不同，不会沿用旧的样式信息。
    /// </summary>
    (StyleInfo Info, StyleInfo[] Array) SharedStyles(TextStyle s)
    {
        var cache = t_styleCache ??= new StyleCacheEntry[2 * StyleCacheSets];
        int set = 2 * (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s) & (StyleCacheSets - 1));
        int fontsGen = _engine.Fonts.Generation;
        var defaultFamilies = _engine.DefaultFontFamilies;
        if (fontsGen >= 0)
        {
            var hit = cache[set];
            if (SameStyleInfoFast(hit, s, fontsGen, defaultFamilies))
                return (hit!.Info, hit.Array);
            hit = cache[set + 1];
            if (SameStyleInfoFast(hit, s, fontsGen, defaultFamilies))
            {
                cache[set + 1] = cache[set];
                cache[set] = hit;
                return (hit!.Info, hit.Array);
            }
            var primaryFast = ResolvePrimary(s, out var queryFast);
            // 字体解析期间若发生并发字体变更，读取解析前已捕获的 fontsGen 可能已过期；重新校验版本号后再入缓存
            int postGen = _engine.Fonts.Generation;
            hit = new StyleCacheEntry(_engine, postGen == fontsGen ? fontsGen : -1, defaultFamilies, _style.LineHeight, CreateStyleInfo(s, primaryFast, queryFast));
            cache[set + 1] = cache[set];
            cache[set] = hit;
            return (hit.Info, hit.Array);
        }

        var primary = ResolvePrimary(s, out var query);
        var hitSlow = cache[set];
        if (!SameStyleInfo(hitSlow, s, primary, query))
        {
            hitSlow = cache[set + 1];
            if (!SameStyleInfo(hitSlow, s, primary, query))
                hitSlow = new StyleCacheEntry(_engine, -1, defaultFamilies, _style.LineHeight, CreateStyleInfo(s, primary, query));
            // 命中的（或新建的）放到第一路，原来第一路的退到第二路
            cache[set + 1] = cache[set];
            cache[set] = hitSlow;
        }
        return (hitSlow!.Info, hitSlow.Array);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool SameStyleInfoFast(StyleCacheEntry? e, TextStyle s, int fontsGen, IReadOnlyList<string> defaultFamilies) =>
        e is not null && e.FontsGeneration == fontsGen && ReferenceEquals(e.Info.Style, s) && ReferenceEquals(e.Engine, _engine)
        && ReferenceEquals(e.DefaultFamilies, defaultFamilies) && e.ParagraphLineHeight.Equals(_style.LineHeight);

    bool SameStyleInfo(StyleCacheEntry? e, TextStyle s, FontFace primary, in FontQuery query) =>
        e is not null && ReferenceEquals(e.Info.Style, s) && ReferenceEquals(e.Engine, _engine) && ReferenceEquals(e.Info.Primary, primary)
        && ReferenceEquals(e.Info.Query.Families, query.Families) && e.ParagraphLineHeight.Equals(_style.LineHeight);

    const int StyleCacheSets = 32;

    /// <summary>样式信息的线程内共享表（两路组相联，按文本样式的对象哈希分组；冲突只会少一次共享）。</summary>
    [ThreadStatic] static StyleCacheEntry[]? t_styleCache;

    sealed class StyleCacheEntry
    {
        public StyleCacheEntry(TextEngine engine, int fontsGeneration, IReadOnlyList<string> defaultFamilies, LineHeight paragraphLineHeight, StyleInfo info)
        {
            Engine = engine;
            FontsGeneration = fontsGeneration;
            DefaultFamilies = defaultFamilies;
            ParagraphLineHeight = paragraphLineHeight;
            Info = info;
            Array = new[] { info };
        }

        public readonly TextEngine Engine;
        public readonly int FontsGeneration;
        public readonly IReadOnlyList<string> DefaultFamilies;
        /// <summary>段落的行高：文本样式没有指定行高时样式信息取它。</summary>
        public readonly LineHeight ParagraphLineHeight;
        public readonly StyleInfo Info;
        public readonly StyleInfo[] Array;
    }

    /// <summary>构建时追加的原文。</summary>
    public string Text => SourceString;

    public ParagraphStyle Style => _style;

    /// <summary>占位盒数量。</summary>
    public int PlaceholderCount => _placeholders.Length;

    /// <summary>
    /// 偏移 <paramref name="offset"/> 处字符的文本样式（构建时 <see cref="ParagraphBuilder.PushStyle"/> 给出的实例）；
    /// 不在任何样式片段内（或越界）时为段落的默认样式 <see cref="ParagraphStyle.TextStyle"/>。
    /// </summary>
    public TextStyle GetStyleAt(int offset)
    {
        foreach (var span in _spanList)
            if (offset >= span.Start && offset < span.End) return span.Style;
        return _style.TextStyle;
    }

    // ------------------------------------------------------------------ 样式

    StyleInfo CreateStyleInfo(TextStyle s)
    {
        var primary = ResolvePrimary(s, out var query);
        return CreateStyleInfo(s, primary, query);
    }

    /// <summary>文本样式的主字型：样式的族名 → 引擎的默认族 → 第一个已注册的族；都没有时为 null。</summary>
    FontFace ResolvePrimary(TextStyle s, out FontQuery query)
    {
        var families = s.FontFamilies is { Count: > 0 } f ? f : _engine.DefaultFontFamilies;
        query = new FontQuery(families, s.FontWeight, s.FontStyle, s.FontStretch);
        var fonts = _engine.Fonts;
        var primary = fonts.Match(query);
        if (primary is null)
        {
            primary = fonts.Match(new FontQuery(_engine.DefaultFontFamilies, s.FontWeight, s.FontStyle, s.FontStretch));
            if (primary is null)
            {
                var names = fonts.FamilyNames;
                if (names.Count > 0) primary = fonts.Match(new FontQuery(names[0], s.FontWeight, s.FontStyle, s.FontStretch));
            }
        }
        return primary ?? NullFontFace.Instance;
    }

    StyleInfo CreateStyleInfo(TextStyle s, FontFace primary, in FontQuery query)
    {
        float letterSpacing = TextStyle.Sanitize(s.LetterSpacing, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
        // CSS Text 3 §8.2：字母间距不为 0 时不应用可选连字（与浏览器相同，关闭 liga / clig / dlig / calt）；
        // 否则连字画成一个字形而它的各个字素单元分别加上间距。放在样式特性之前，显式设置的特性仍然优先（后出现的覆盖先出现的）
        int implicitCount = letterSpacing != 0 ? s_noOptionalLigatures.Length : 0;
        int explicitCount = s.Features?.Count ?? 0;
        FontFeature[]? features = null;
        if (explicitCount == 0)
        {
            if (implicitCount > 0) features = s_noOptionalLigatures;
        }
        else
        {
            features = new FontFeature[implicitCount + explicitCount];
            for (int i = 0; i < implicitCount; i++) features[i] = s_noOptionalLigatures[i];
            for (int i = 0; i < explicitCount; i++) features[implicitCount + i] = new FontFeature(s.Features![i].Tag, s.Features[i].Value);
        }
        return new StyleInfo
        {
            Style = s,
            Query = query,
            Primary = primary,
            PrimaryVariation = ResolveVariation(primary, s),
            Paint = s.Foreground is { } brush ? new Paint(brush) : new Paint(s.Color),
            Size = s.EffectiveFontSize,
            LetterSpacing = letterSpacing,
            WordSpacing = TextStyle.Sanitize(s.WordSpacing, -TextStyle.MaxFontSize, TextStyle.MaxFontSize),
            LineHeight = s.LineHeight ?? _style.LineHeight,
            Features = features,
        };
    }

    static readonly FontFeature[] s_noOptionalLigatures =
    {
        new("liga", 0), new("clig", 0), new("dlig", 0), new("calt", 0),
    };

    static readonly uint WghtAxisTag = OpenType.OpenTypeTag.Make("wght");
    static readonly uint SlntAxisTag = OpenType.OpenTypeTag.Make("slnt");
    static readonly uint ItalAxisTag = OpenType.OpenTypeTag.Make("ital");

    static VariationAxis? FindAxis(IReadOnlyList<VariationAxis> axes, uint tag)
    {
        for (int i = 0; i < axes.Count; i++)
            if (axes[i].Tag == tag) return axes[i];
        return null;
    }

    static bool TryGetVariationValue(in FontVariation variation, uint tag, out float value)
    {
        value = 0f;
        bool found = false;
        var settings = variation.Settings;
        // 后设置者胜，与 CSS font-variation-settings / FvarTable.Normalize 一致
        for (int i = 0; i < settings.Length; i++)
        {
            if (settings[i].Tag == tag && !float.IsNaN(settings[i].Value))
            {
                value = settings[i].Value;
                found = true;
            }
        }
        return found;
    }

    /// <summary>
    /// 计算样式在指定字型上实际生效的可变轴取值：当字型带有 <c>wght</c> 轴且样式未显式指定 <c>wght</c> 时，
    /// 按 <see cref="TextStyle.FontWeight"/>（夹紧到轴范围）补全；显式 <c>wght</c> 始终优先，静态字体与平台字形保持原样。
    /// </summary>
    internal static FontVariation ResolveVariation(FontFace face, TextStyle style)
    {
        var variation = style.Variation;
        if (face.OutlineFormat == OutlineFormat.Platform) return variation;
        var wghtAxis = FindAxis(face.Axes, WghtAxisTag);
        if (wghtAxis is null) return variation;

        if (TryGetVariationValue(variation, WghtAxisTag, out _)) return variation;

        if (variation.IsDefault && face is VariedFontFace vf)
        {
            if (TryGetVariationValue(vf.Variation, WghtAxisTag, out _)) return variation;
            float vw = Math.Clamp((float)style.FontWeight.Value, wghtAxis.MinValue, wghtAxis.MaxValue);
            if (vw == wghtAxis.DefaultValue) return variation;
            var baseSettings = vf.Variation.Settings;
            Span<VariationSetting> merged = baseSettings.Length < 16
                ? stackalloc VariationSetting[baseSettings.Length + 1]
                : new VariationSetting[baseSettings.Length + 1];
            baseSettings.CopyTo(merged);
            merged[baseSettings.Length] = new VariationSetting(WghtAxisTag, vw);
            return new FontVariation((ReadOnlySpan<VariationSetting>)merged);
        }

        float w = Math.Clamp((float)style.FontWeight.Value, wghtAxis.MinValue, wghtAxis.MaxValue);
        if (w == wghtAxis.DefaultValue) return variation;

        var existing = variation.Settings;
        Span<VariationSetting> combined = existing.Length < 16
            ? stackalloc VariationSetting[existing.Length + 1]
            : new VariationSetting[existing.Length + 1];
        existing.CopyTo(combined);
        combined[existing.Length] = new VariationSetting(WghtAxisTag, w);
        return new FontVariation((ReadOnlySpan<VariationSetting>)combined);
    }

    /// <summary>
    /// 按实际渲染字重与倾斜状态决定是否启用合成加粗 / 合成倾斜：可变字体有 <c>wght</c> 轴时以生效的 <c>wght</c>
    /// 坐标为准（且显式较轻的 <c>wght</c> 不叠加合成加粗），有 <c>slnt</c>/<c>ital</c> 非零取值时不叠加合成倾斜。
    /// </summary>
    internal static GlyphRunFlags ComputeSyntheticFlags(FontFace face, TextStyle style, in FontVariation variation)
    {
        var synthetic = GlyphRunFlags.None;
        var d = face.Descriptor;

        if (style.FontWeight.Value >= 600)
        {
            bool applyBold;
            if (face.OutlineFormat != OutlineFormat.Platform && FindAxis(face.Axes, WghtAxisTag) is { } wghtAxis)
            {
                var effectiveVar = variation.IsDefault && face is VariedFontFace vf ? vf.Variation : variation;
                bool explicitWght = TryGetVariationValue(style.Variation, WghtAxisTag, out float explicitValue);
                float actualWeight = TryGetVariationValue(effectiveVar, WghtAxisTag, out float w)
                    ? Math.Clamp(w, wghtAxis.MinValue, wghtAxis.MaxValue)
                    : wghtAxis.DefaultValue;
                applyBold = (!explicitWght || explicitValue >= 600f) && actualWeight < 600f;
            }
            else
            {
                applyBold = d.Weight.Value < 600;
            }
            if (applyBold) synthetic |= GlyphRunFlags.SyntheticBold;
        }

        if (style.FontStyle != FontStyle.Normal && d.Style == FontStyle.Normal)
        {
            bool hasSlantedVariation = false;
            if (face.OutlineFormat != OutlineFormat.Platform && face.Axes.Count > 0)
            {
                var effectiveVar = variation.IsDefault && face is VariedFontFace vf ? vf.Variation : variation;
                if (FindAxis(face.Axes, SlntAxisTag) is { } slntAxis)
                {
                    float slnt = TryGetVariationValue(effectiveVar, SlntAxisTag, out float sv)
                        ? Math.Clamp(sv, slntAxis.MinValue, slntAxis.MaxValue)
                        : slntAxis.DefaultValue;
                    if (slnt != 0f) hasSlantedVariation = true;
                }
                if (!hasSlantedVariation && FindAxis(face.Axes, ItalAxisTag) is { } italAxis)
                {
                    float ital = TryGetVariationValue(effectiveVar, ItalAxisTag, out float iv)
                        ? Math.Clamp(iv, italAxis.MinValue, italAxis.MaxValue)
                        : italAxis.DefaultValue;
                    if (ital != 0f) hasSlantedVariation = true;
                }
            }
            if (!hasSlantedVariation) synthetic |= GlyphRunFlags.SyntheticOblique;
        }

        return synthetic;
    }

    /// <summary>CSS 行内盒的竖直范围：上升 + 下降 + 行间距（normal），或指定行高，按半行距分配到上下。</summary>
    static void ComputeVerticalMetrics(StyleInfo style, FontFace face, in FontVariation variation, out float above, out float below)
    {
        var m = OpenType.OpenTypeFace.MetricsFor(face, variation);
        float scale = m.GetScale(style.Size);
        float a = m.Ascender * scale, d = -m.Descender * scale, gap = Math.Max(0, m.LineGap) * scale;
        float lh = style.LineHeight.Resolve(style.Size, a + d + gap);
        float half = (lh - (a + d)) / 2;
        above = a + half;
        below = d + half;
    }

    // ------------------------------------------------------------------ 大小写变换

    void ApplyTextTransform(string source, ref char[]? mutableText, Span<int> charStyle, Span<CharFlags> flags)
    {
        bool any = false, capitalize = false;
        foreach (var s in _styles)
        {
            any |= s.Style.TextTransform != TextTransform.None;
            capitalize |= s.Style.TextTransform == TextTransform.Capitalize;
        }
        if (!any) return;
        var t = mutableText ??= source.ToCharArray();
        for (int i = 0; i < t.Length;)
        {
            int cp = CodePoint.Decode(t, i, out int len);
            var tr = _styles[charStyle[i]].Style.TextTransform;
            if ((flags[i] & CharFlags.Placeholder) == 0 && (tr == TextTransform.Uppercase || tr == TextTransform.Lowercase))
                Replace(i, len, tr == TextTransform.Uppercase ? UnicodeData.ToUpper(cp) : UnicodeData.ToLower(cp));
            i += len;
        }
        if (!capitalize) return;
        var words = TextSegmenter.EnumerateWords(SourceSpan);
        while (words.MoveNext())
        {
            var w = words.Current;
            if (!w.IsWordLike) continue;
            for (int i = w.Start; i < w.End;)
            {
                int cp = CodePoint.Decode(t, i, out int len);
                if (IsLetter(UnicodeData.GetGeneralCategory(cp)))
                {
                    if (_styles[charStyle[i]].Style.TextTransform == TextTransform.Capitalize) Replace(i, len, UnicodeData.ToTitle(cp));
                    break;
                }
                i += len;
            }
        }

        void Replace(int index, int length, int mapped)
        {
            // 只做不改变 UTF-16 长度的映射，保证偏移与原文一一对应
            if (CodePoint.Utf16Length(mapped) == length) CodePoint.Encode(mapped, t.AsSpan(index, length));
        }
    }

    static bool IsLetter(GeneralCategory gc) => gc <= GeneralCategory.OtherLetter;

    static bool IsLetterOrNumber(GeneralCategory gc) => gc <= GeneralCategory.OtherLetter || (gc >= GeneralCategory.DecimalNumber && gc <= GeneralCategory.OtherNumber);

    // ------------------------------------------------------------------ 空白处理（CSS Text 3 §4.1.1 第一阶段）

    static bool IsSegmentBreak(char c) => c == '\n' || c == '\r';

    unsafe void ProcessWhiteSpace(string source, ref char[]? mutableText, Span<CharFlags> flags)
    {
        if (!_style.CollapsesSpaces) return;
        var srcSpan = mutableText is not null ? mutableText.AsSpan() : source.AsSpan();
        int n = srcSpan.Length;
        if (n == 0) return;

        // 指针单趟快速扫描：无占位符且无控制符、制表符、换行、前导空格或连续空格时，空白折叠结果恒等，省去 char[] 分配与 5 轮遍历
        if (_placeholders.Length == 0)
        {
            bool clean = true;
            fixed (char* p = srcSpan)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = p[i];
                    if (c < ' ' || (c == ' ' && (i == 0 || p[i - 1] == ' '))
                        || (c >= 0x85 && (c == 0x85 || c == 0x2028 || c == 0x2029)))
                    {
                        clean = false;
                        break;
                    }
                }
            }
            if (clean) return;
        }

        var t = mutableText ??= source.ToCharArray();
        bool preserveNewlines = _style.PreservesNewlines;
        for (int i = 0; i < n; i++)
            if (t[i] == '\t') t[i] = ' ';

        // 1. 换行符前后的空格移除
        for (int i = 0; i < n; i++)
        {
            if (!IsSegmentBreak(t[i])) continue;
            for (int j = i - 1; j >= 0 && t[j] == ' '; j--) flags[j] |= CharFlags.Removed;
            int k = i + 1;
            for (; k < n && t[k] == ' '; k++) flags[k] |= CharFlags.Removed;
        }

        // 2. normal / nowrap：连续的换行折叠为一个，再转换为空格（两侧都是东亚宽字符时移除）
        if (!preserveNewlines)
        {
            int prevKept = -1;          // 上一个未移除的字符
            for (int i = 0; i < n; i++)
            {
                if ((flags[i] & CharFlags.Removed) != 0) continue;
                if (IsSegmentBreak(t[i]))
                {
                    if (prevKept >= 0 && IsSegmentBreak(SourceSpan[prevKept]))
                        flags[i] |= CharFlags.Removed;
                    else
                    {
                        int next = i + 1;
                        while (next < n && ((flags[next] & CharFlags.Removed) != 0 || IsSegmentBreak(t[next]))) next++;
                        if (prevKept >= 0 && next < n && IsEastAsianNonHangul(CodePoint.DecodeBefore(t, prevKept + 1, out _))
                            && IsEastAsianNonHangul(CodePoint.Decode(t, next)))
                            flags[i] |= CharFlags.Removed;
                        else
                        {
                            t[i] = ' ';
                            prevKept = i;
                        }
                    }
                    continue;
                }
                prevKept = i;
            }
        }

        // 3. 连续的可折叠空格只保留第一个；段落开头（以及强制换行之后）的空格移除
        bool afterSpace = true;
        for (int i = 0; i < n; i++)
        {
            if ((flags[i] & CharFlags.Removed) != 0) continue;
            char c = t[i];
            if (c == ' ' && (flags[i] & CharFlags.Placeholder) == 0)
            {
                if (afterSpace) flags[i] |= CharFlags.Removed;
                afterSpace = true;
            }
            else afterSpace = c < 0x80 ? c is '\n' or '\r' or '\u000B' or '\u000C' : IsHardBreakChar(c);
        }

        for (int i = 0; i < n; i++)
            if ((flags[i] & CharFlags.Removed) != 0) t[i] = Zwsp;
    }

    static bool IsEastAsianNonHangul(int cp)
    {
        var w = UnicodeData.GetEastAsianWidth(cp);
        if (w != EastAsianWidth.Wide && w != EastAsianWidth.Fullwidth && w != EastAsianWidth.Halfwidth) return false;
        return UnicodeData.GetScript(cp) != Script.Hangul;
    }

    /// <summary>UAX #14 的强制换行类别 BK / CR / LF / NL。</summary>
    static bool IsHardBreakChar(int cp)
    {
        var c = UnicodeData.GetLineBreakClass(cp);
        return c == LineBreakClass.BK || c == LineBreakClass.CR || c == LineBreakClass.LF || c == LineBreakClass.NL;
    }

    // ------------------------------------------------------------------ 字素簇与断行机会

    /// <summary>
    /// 字素簇边界（升序，首项 0，末项为文本长度；空文本只有 0）。
    /// 占位盒是原子行内盒：它的前后总是边界（否则前置字符 Prepend 或其后的组合标记会把 U+FFFC 并入文本簇，占位盒随之丢失）。
    /// </summary>
    unsafe ReadOnlySpan<int> ComputeGraphemes(BuildScratch scratch)
    {
        var textSpan = TextSpanOf(_text);
        int n = textSpan.Length;
        // 边界数不超过文本长度 + 1（与占位盒两侧归并去重之后仍严格递增、不超过文本长度）
        var buffer = BuildScratch.Take(ref scratch.Graphemes, n + 1);
        if (_placeholders.Length == 0 && n > 0)
        {
            // 纯安全 BMP 快速路径（UAX #29 GB999：ASCII 0x20..0x7E、汉字 0x4E00..0x9FFF、全角标点 0xFF01..0xFF5E、
            // CJK 常规标点 0x3000..0x3029 与破折号 U+2014 均为 GCB=Other、非 ExtPict、非 InCB，相邻必为字素边界）
            fixed (char* pt = textSpan)
            fixed (int* pb = buffer)
            {
                bool allSimple = true;
                for (int idx = 0; idx < n; idx++)
                {
                    char c = pt[idx];
                    if ((uint)(c - 0x20) < (0x7F - 0x20)
                        || (uint)(c - 0x4E00) <= (0x9FFF - 0x4E00)
                        || (uint)(c - 0xFF01) <= (0xFF5E - 0xFF01)
                        || (uint)(c - 0x3000) <= (0x3029 - 0x3000)
                        || c == '\u2014')
                    {
                        pb[idx] = idx;
                    }
                    else
                    {
                        allSimple = false;
                        break;
                    }
                }
                if (allSimple)
                {
                    pb[n] = n;
                    return buffer.Slice(0, n + 1);
                }
            }
        }
        int count = 0;
        var e = TextSegmenter.EnumerateGraphemes(textSpan);
        while (e.MoveNext()) buffer[count++] = e.Current.Start;
        buffer[count++] = n;
        if (_placeholders.Length == 0) return buffer.Slice(0, count);

        // 与占位盒两侧的边界（同样升序）归并去重
        var merged = new List<int>(count + 2 * _placeholders.Length);
        int i = 0, k = 0, extra = 2 * _placeholders.Length;
        while (i < count || k < extra)
        {
            int v;
            if (k >= extra) v = buffer[i++];
            else
            {
                int pv = _placeholders[k >> 1].Offset + (k & 1);
                if (i < count && buffer[i] <= pv) v = buffer[i++];
                else
                {
                    v = pv;
                    k++;
                }
            }
            if (merged.Count == 0 || merged[merged.Count - 1] < v) merged.Add(v);
        }
        for (int j = 0; j < merged.Count; j++) buffer[j] = merged[j];
        return buffer.Slice(0, merged.Count);
    }

    // 仅含 UAX #14 类别 SP / AL / NU 的安全 ASCII 位掩码（在此字符集内断行机会当且仅当 t[i-1]==' ' && t[i]!=' '，且末尾强制断行）
    const ulong SafeAsciiBreakLo = (1UL << ' ') | (1UL << '#') | (1UL << '&') | (1UL << '*')
        | (0x3FFUL << '0') | (1UL << '<') | (1UL << '=') | (1UL << '>');
    const ulong SafeAsciiBreakHi = (1UL << ('@' - 64)) | (0x3FFFFFFUL << ('A' - 64)) | (1UL << ('^' - 64))
        | (1UL << ('_' - 64)) | (1UL << ('`' - 64)) | (0x3FFFFFFUL << ('a' - 64)) | (1UL << ('~' - 64));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool IsSafeAsciiBreakChar(char c) =>
        c < 64 ? ((SafeAsciiBreakLo >> c) & 1UL) != 0 : c < 128 && ((SafeAsciiBreakHi >> (c - 64)) & 1UL) != 0;

    internal bool TryUpdateFastSingleAscii(TextEngine engine, ParagraphStyle style, string text, List<StyleSpan> spans)
    {
        int n = text.Length;
        if (_isShared || n == 0 || _rich is not null || _levels is not null || _unitOfChar is not null
            || _directGlyphs is null || !ReferenceEquals(_engine, engine))
            return false;
        if (spans.Count > 1 || (spans.Count == 1 && (spans[0].Start != 0 || spans[0].End != n)))
            return false;
        if (style.Direction == ParagraphDirection.RightToLeft
            || style.WordBreak != WordBreak.Normal
            || style.WhiteSpace == WhiteSpace.BreakSpaces
            || !ReferenceEquals(engine.Shaper, OpenTypeShaper.Instance))
            return false;

        StyleInfo strutFast;
        StyleInfo[] stylesFast;
        if (spans.Count == 0 || ReferenceEquals(spans[0].Style, style.TextStyle))
            (strutFast, stylesFast) = SharedStyles(style.TextStyle);
        else
        {
            strutFast = SharedStyles(style.TextStyle).Info;
            stylesFast = SharedStyles(spans[0].Style).Array;
        }
        var info0 = stylesFast[0];
        if (info0.Style.TextTransform != TextTransform.None
            || (info0.Features is not null && info0.Features.Length > 0 && !ReferenceEquals(info0.Features, s_noOptionalLigatures))
            || !info0.PrimaryVariation.IsDefault
            || info0.Primary is not OpenType.OpenTypeFace otFace)
            return false;

        Item[]? itemsBuf = _items;
        Unit[]? unitsBuf = _units;
        Segment[]? segsBuf = _segments;
        ushort[]? directGlyphsBuf = _directGlyphs;
        if (!TryPopulateFastSingleAscii(style, text.AsSpan(), otFace, info0, strutFast,
                ref itemsBuf, ref unitsBuf, out int fastUnitCount, ref segsBuf, out int fastSegCount,
                ref directGlyphsBuf, canReuseDirectGlyphs: !_directGlyphsShared, out float fastAbove, out float fastBelow, out float fastXHeight))
            return false;
        if (!ReferenceEquals(directGlyphsBuf, _directGlyphs)) _directGlyphsShared = false;

        _style = style;
        _source = text;
        _sourceLength = text.Length;
        _text = text;
        _shapeText = text;
        _pendingLiveText = false;
        _strutStyle = strutFast;
        _styles = stylesFast;
        _strutAbove = fastAbove;
        _strutBelow = fastBelow;
        _strutXHeight = fastXHeight;
        _singleParaLevel = 0;
        _items = itemsBuf!;
        _pieces = s_singleDirectPiece;
        _directGlyphs = directGlyphsBuf;
        _units = unitsBuf!;
        _unitCount = fastUnitCount;
        _segments = segsBuf!;
        _segmentCount = fastSegCount;

        if (_paintData is not null)
        {
            _reusableFastPaintData = _paintData;
            _paintData = null;
        }
        // 文字已变：可复用绘制数据中的旧字形串不得再被按单元区间命中
        if (_reusableFastPaintData is { Runs.Length: 1 } rp)
            rp.Runs[0] = default;
        if (_layoutExtras is { } ex)
        {
            ex.PrevPaintRuns = null;
            ex.Reflow = null;
            ex.SegmentPaintData = null;
            ex.SegmentBreaks = null;
            ex.RangeMaskData = null;
            ex.RangeMaskBreaks = null;
            ex.Prefix = null;
            ex.GlyphPrefix = null;
            ex.Ellipses?.Clear();
        }
        _laidOut = false;
        _maxWidth = float.NaN;
        _exceeded = false;
        _width = 0f;
        _height = 0f;
        _minIntrinsic = float.NaN;
        _maxIntrinsic = float.NaN;
        return true;
    }

    /// <summary>
    /// 纯文本内容原地快更（样式、字体与段落配置完全不变）：直接复用当前 <see cref="_style"/>、<see cref="_strutStyle"/>、
    /// <see cref="_styles"/> 与主字型，一步原地刷新 <see cref="_units"/> / <see cref="_segments"/> / <see cref="_directGlyphs"/>，
    /// 彻底跳过 <see cref="ParagraphBuilder"/> 构造与样式表查询。仅对非共享、无富文本、当前已命中单样式 ASCII 快路径的布局生效。
    /// </summary>
    public bool TryUpdateTextOnlyFastAscii(string text)
    {
        if (string.IsNullOrEmpty(text) || _isShared || _rich is not null)
            return false;
        if (_items.Length != 1 || _styles.Length != 1)
            return false;
        var info0 = _styles[0];

        Item[]? itemsBuf = _items;
        Unit[]? unitsBuf = _units;
        Segment[]? segsBuf = _segments;
        ushort[]? directGlyphsBuf = _directGlyphs;
        int fastUnitCount, fastSegCount;
        float fastAbove = _strutAbove, fastBelow = _strutBelow, fastXHeight = _strutXHeight;

        if (_directGlyphs is not null && info0.PrimaryVariation.IsDefault && info0.Primary is OpenType.OpenTypeFace otFace
            && TryPopulateFastSingleAscii(_style, text.AsSpan(), otFace, info0, _strutStyle,
                ref itemsBuf, ref unitsBuf, out fastUnitCount, ref segsBuf, out fastSegCount,
                ref directGlyphsBuf, canReuseDirectGlyphs: !_directGlyphsShared, out fastAbove, out fastBelow, out fastXHeight))
        {
            _directGlyphsHasSkipped = false;
        }
        else if (TryPopulateFastShapedAscii(text.AsSpan(),
                ref itemsBuf, ref unitsBuf, out fastUnitCount, ref segsBuf, out fastSegCount,
                ref directGlyphsBuf, canReuseDirectGlyphs: !_directGlyphsShared, out bool hasSkipped))
        {
            _pieces = s_singleDirectPiece;
            _directGlyphsHasSkipped = hasSkipped;
        }
        else
        {
            return false;
        }
        if (!ReferenceEquals(directGlyphsBuf, _directGlyphs)) _directGlyphsShared = false;

        _source = text;
        _sourceLength = text.Length;
        _text = text;
        _shapeText = text;
        ApplyFastAsciiUpdate(itemsBuf!, directGlyphsBuf!, unitsBuf!, fastUnitCount, segsBuf!, fastSegCount, fastAbove, fastBelow, fastXHeight);
        return true;
    }

    /// <summary>
    /// 零字符串分配的纯文本原地快更（design/39 D87）：直接从 <see cref="ReadOnlySpan{Char}"/> 整形并拷贝到复用的
    /// <see cref="_fastTextChars"/> 缓冲，<see cref="Text"/> 仅在被外部读取时惰性物化，消除每帧数百次 <see cref="string"/> 分配。
    /// </summary>
    public bool TryUpdateTextOnlyFastAscii(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || _isShared || _rich is not null)
            return false;
        if (_items.Length != 1 || _styles.Length != 1)
            return false;
        var info0 = _styles[0];

        Item[]? itemsBuf = _items;
        Unit[]? unitsBuf = _units;
        Segment[]? segsBuf = _segments;
        ushort[]? directGlyphsBuf = _directGlyphs;
        int fastUnitCount, fastSegCount;
        float fastAbove = _strutAbove, fastBelow = _strutBelow, fastXHeight = _strutXHeight;

        if (_directGlyphs is not null && info0.PrimaryVariation.IsDefault && info0.Primary is OpenType.OpenTypeFace otFace
            && TryPopulateFastSingleAscii(_style, text, otFace, info0, _strutStyle,
                ref itemsBuf, ref unitsBuf, out fastUnitCount, ref segsBuf, out fastSegCount,
                ref directGlyphsBuf, canReuseDirectGlyphs: !_directGlyphsShared, out fastAbove, out fastBelow, out fastXHeight))
        {
            _directGlyphsHasSkipped = false;
        }
        else if (TryPopulateFastShapedAscii(text,
                ref itemsBuf, ref unitsBuf, out fastUnitCount, ref segsBuf, out fastSegCount,
                ref directGlyphsBuf, canReuseDirectGlyphs: !_directGlyphsShared, out bool hasSkipped))
        {
            _pieces = s_singleDirectPiece;
            _directGlyphsHasSkipped = hasSkipped;
        }
        else
        {
            return false;
        }
        if (!ReferenceEquals(directGlyphsBuf, _directGlyphs)) _directGlyphsShared = false;

        if (_fastTextChars is null || _fastTextChars.Length < text.Length)
            _fastTextChars = new char[Math.Max(text.Length, 32)];
        text.CopyTo(_fastTextChars);
        _source = null;
        _sourceLength = text.Length;
        _text = _fastTextChars;
        _shapeText = _fastTextChars;
        ApplyFastAsciiUpdate(itemsBuf!, directGlyphsBuf!, unitsBuf!, fastUnitCount, segsBuf!, fastSegCount, fastAbove, fastBelow, fastXHeight);
        return true;
    }

    void ApplyFastAsciiUpdate(
        Item[] items, ushort[] directGlyphs, Unit[] units, int unitCount, Segment[] segments, int segCount,
        float strutAbove, float strutBelow, float strutXHeight)
    {
        _pendingLiveText = false;
        _strutAbove = strutAbove;
        _strutBelow = strutBelow;
        _strutXHeight = strutXHeight;
        _items = items;
        _directGlyphs = directGlyphs;
        _units = units;
        _unitCount = unitCount;
        _segments = segments;
        _segmentCount = segCount;

        if (_paintData is not null)
        {
            _reusableFastPaintData = _paintData;
            _paintData = null;
        }
        if (_reusableFastPaintData is { Runs.Length: 1 } rp)
            rp.Runs[0] = default;
        if (_layoutExtras is { } ex)
        {
            ex.PrevPaintRuns = null;
            ex.Reflow = null;
            ex.SegmentPaintData = null;
            ex.SegmentBreaks = null;
            ex.RangeMaskData = null;
            ex.RangeMaskBreaks = null;
            ex.Prefix = null;
            ex.GlyphPrefix = null;
            ex.Ellipses?.Clear();
        }
        _laidOut = false;
        _maxWidth = float.NaN;
        _exceeded = false;
        _width = 0f;
        _height = 0f;
        _minIntrinsic = float.NaN;
        _maxIntrinsic = float.NaN;
    }

    static unsafe bool TryPopulateFastSingleAscii(
        ParagraphStyle paragraphStyle,
        ReadOnlySpan<char> text,
        OpenType.OpenTypeFace otFace,
        StyleInfo info0,
        StyleInfo strutStyle,
        ref Item[]? itemsBuf,
        ref Unit[]? unitsBuf,
        out int unitCountOut,
        ref Segment[]? segmentsBuf,
        out int segCountOut,
        ref ushort[]? directGlyphsBuf,
        bool canReuseDirectGlyphs,
        out float strutAboveOut,
        out float strutBelowOut,
        out float strutXHeightOut)
    {
        unitCountOut = 0;
        segCountOut = 0;
        strutAboveOut = strutBelowOut = strutXHeightOut = 0;
        if (!info0.PrimaryVariation.IsDefault) return false;

        var ascii = otFace.LayoutData.GetAsciiFastTable(info0.Style.Locale);
        if (!ascii.IsEnabled) return false;

        int n = text.Length;
        bool collapsesSpaces = paragraphStyle.CollapsesSpaces;
        bool hasLatin = false;
        bool needsLineBreak = false;
        int segCount = 1;

        fixed (char* pt = text)
        {
            for (int i = 0; i < n; i++)
            {
                char c = pt[i];
                if ((uint)(c - 0x20) >= (0x7F - 0x20)) return false;
                if (!ascii.IsSafe(c)) return false;
                if (collapsesSpaces && c == ' ' && (i == 0 || pt[i - 1] == ' ')) return false;

                if (IsSafeAsciiBreakChar(c))
                {
                    if ((uint)(c - 'A') <= 25u || (uint)(c - 'a') <= 25u) hasLatin = true;
                }
                else if (c is '.' or ',' or ':' or ';')
                {
                    // UAX #14 LB13 (× IS) & LB25 (IS × NU) / LB7 (× SP)：前面非空且后面是数字、空格或段尾时绝不断开
                    if (i == 0 || pt[i - 1] == ' ') needsLineBreak = true;
                    else if (i + 1 < n)
                    {
                        char next = pt[i + 1];
                        if (next != ' ' && (uint)(next - '0') > 9u) needsLineBreak = true;
                    }
                }
                else if (c == '+' && i == 0 && n > 1 && (uint)(pt[1] - '0') <= 9u)
                {
                    // UAX #14 LB25 (PR × NU)：段首正号紧跟数字不产生断点
                }
                else
                {
                    needsLineBreak = true;
                }

                if (!needsLineBreak && i > 0 && pt[i - 1] == ' ' && c != ' ') segCount++;
            }
        }

        byte[]? rentedBreaks = null;
        Span<byte> breakFlags = needsLineBreak
            ? (n + 1 <= 256 ? stackalloc byte[n + 1] : (rentedBreaks = System.Buffers.ArrayPool<byte>.Shared.Rent(n + 1)).AsSpan(0, n + 1))
            : default;
        try
        {
            if (needsLineBreak)
            {
                breakFlags.Clear();
                var e = TextSegmenter.EnumerateLineBreaks(text, paragraphStyle.LineBreak);
                while (e.MoveNext())
                {
                    var o = e.Current;
                    breakFlags[o.Position] = o.IsMandatory ? (byte)2 : (byte)1;
                }
                breakFlags[0] = 0;
                segCount = 0;
                for (int i = 0; i < n; i++)
                    if (i + 1 == n || breakFlags[i + 1] != 0) segCount++;
            }

            ComputeVerticalMetrics(strutStyle, strutStyle.Primary, strutStyle.PrimaryVariation, out strutAboveOut, out strutBelowOut);
            var strutMetrics = OpenType.OpenTypeFace.MetricsFor(strutStyle.Primary, strutStyle.PrimaryVariation);
            strutXHeightOut = strutMetrics.XHeight * strutMetrics.GetScale(strutStyle.Size);

            var single = new Item
            {
                Start = 0,
                End = n,
                Level = 0,
                Script = hasLatin ? Script.Latin : Script.Common,
                Style = 0,
                Face = otFace,
                Variation = info0.PrimaryVariation,
                Placeholder = -1,
            };
            if (ReferenceEquals(info0, strutStyle))
            {
                single.Above = strutAboveOut;
                single.Below = strutBelowOut;
            }
            else
            {
                ComputeVerticalMetrics(info0, otFace, single.Variation, out single.Above, out single.Below);
            }
            float shift = TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
            if (shift != 0)
            {
                single.Above += shift;
                single.Below -= shift;
            }
            single.Synthetic = ComputeSyntheticFlags(otFace, info0.Style, single.Variation);

            if (itemsBuf is null || itemsBuf.Length != 1)
                itemsBuf = new Item[1];
            itemsBuf[0] = single;

            ushort[] directGlyphs;
            if (canReuseDirectGlyphs && directGlyphsBuf is not null && directGlyphsBuf.Length >= n)
                directGlyphs = directGlyphsBuf;
            else
                directGlyphs = directGlyphsBuf = new ushort[canReuseDirectGlyphs ? Math.Max(n, Math.Max(16, (directGlyphsBuf?.Length ?? 0) * 2)) : n];
            Unit[] units;
            if (unitsBuf is null)
                units = unitsBuf = new Unit[n];
            else if (unitsBuf.Length < n)
                units = unitsBuf = new Unit[Math.Max(n, Math.Max(8, unitsBuf.Length * 2))];
            else
                units = unitsBuf;

            Segment[] segments;
            if (segmentsBuf is null)
                segments = segmentsBuf = new Segment[segCount];
            else if (segmentsBuf.Length < segCount)
                segments = segmentsBuf = new Segment[Math.Max(segCount, segmentsBuf.Length * 2)];
            else
                segments = segmentsBuf;

            float scale = otFace.Metrics.GetScale(info0.Size);
            float letterSpacing = info0.LetterSpacing;
            float wordSpacing = info0.WordSpacing;
            UnitFlags spaceFlags = paragraphStyle.WhiteSpace != WhiteSpace.Pre ? (UnitFlags.Space | UnitFlags.Hang) : UnitFlags.Space;
            var glyphTable = ascii.Glyphs;
            var advTable = ascii.Advances;
            bool anyKern = (ascii.KernFirstLo | ascii.KernFirstHi) != 0;

            int segStart = 0, segIdx = 0;
            float segWidth = 0f;

            fixed (char* pt = text)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = pt[i];
                    int tIdx = c - 0x20;
                    directGlyphs[i] = glyphTable[tIdx];

                    bool isLast = i + 1 == n;
                    bool breakAfter = isLast || (needsLineBreak ? breakFlags[i + 1] != 0 : (c == ' ' && pt[i + 1] != ' '));
                    int baseAdv = advTable[tIdx];
                    float adv;
                    if (!isLast && anyKern)
                    {
                        int kern = ascii.GetPairKern(c, pt[i + 1], hasLatin);
                        if (!breakAfter)
                        {
                            adv = (baseAdv + kern) * scale + letterSpacing;
                            if (c == ' ') adv += wordSpacing;
                        }
                        else
                        {
                            adv = baseAdv * scale + letterSpacing;
                            if (c == ' ') adv += wordSpacing;
                            if (kern != 0) adv += kern * scale;
                        }
                    }
                    else
                    {
                        adv = baseAdv * scale + letterSpacing;
                        if (c == ' ') adv += wordSpacing;
                    }

                    UnitFlags uf = c == ' ' ? spaceFlags : UnitFlags.None;
                    if (breakAfter)
                        uf |= isLast ? (UnitFlags.BreakAfter | UnitFlags.MandatoryBreakAfter) : UnitFlags.BreakAfter;

                    units[i] = new Unit
                    {
                        Start = i,
                        End = i + 1,
                        Piece = 0,
                        GlyphStart = i,
                        Advance = adv,
                        GlyphCount = 1,
                        Flags = uf,
                    };

                    segWidth += adv;
                    if (breakAfter)
                    {
                        int hangStart = i + 1;
                        float hang = 0f;
                        while (hangStart > segStart && (units[hangStart - 1].Flags & UnitFlags.Hang) != 0)
                        {
                            hangStart--;
                            hang += units[hangStart].Advance;
                        }
                        segments[segIdx++] = new Segment
                        {
                            UnitStart = segStart,
                            UnitEnd = i + 1,
                            HangStart = hangStart,
                            Width = segWidth,
                            Hang = hang,
                            Mandatory = isLast,
                        };
                        segStart = i + 1;
                        segWidth = 0f;
                    }
                }
            }

            directGlyphsBuf = directGlyphs;
            unitCountOut = n;
            segCountOut = segCount;
            return true;
        }
        finally
        {
            if (rentedBreaks is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rentedBreaks);
        }
    }

    /// <summary>
    /// 每个位置之前的断行机会（0 不可断，1 可断，2 强制）。可选断点在去掉折叠字符（工作文本中的 ZWSP）的文本上计算再映射回原文：
    /// 否则 ZWSP（类别 ZW）会在原本不可断开处制造断点，例如东亚字符之间被移除的换行符后面紧跟避头标点「。」或 keep-all 的表意文字。
    /// </summary>
    unsafe Span<byte> ComputeBreaks(ReadOnlySpan<int> graphemes, Span<CharFlags> flags, BuildScratch scratch)
    {
        var t = TextSpanOf(_text);
        int n = t.Length;
        int removedCount = 0;
        for (int i = 0; i < n; i++)
            if ((flags[i] & CharFlags.Removed) != 0) removedCount++;

        var wb = _style.WordBreak;
        bool breakSpaces = _style.WhiteSpace == WhiteSpace.BreakSpaces;
        Span<byte> breaks;

        if (removedCount == 0 && graphemes.Length == n + 1)
        {
            breaks = BuildScratch.Take(ref scratch.Breaks, n + 1);
            if (n > 0)
            {
                // 纯 {SP, AL, NU} ASCII 快速路径：单趟扫描直接写出全部断点，跳过 UAX #14 状态机与 raw 缓冲复制
                if (wb == WordBreak.Normal && !breakSpaces)
                {
                    bool allSafe = true;
                    fixed (char* pt = t)
                    fixed (byte* pb = breaks)
                    {
                        char prev = pt[0];
                        if (!IsSafeAsciiBreakChar(prev)) allSafe = false;
                        else
                        {
                            for (int i = 1; i < n; i++)
                            {
                                char c = pt[i];
                                if (!IsSafeAsciiBreakChar(c)) { allSafe = false; break; }
                                if (prev == ' ' && c != ' ') pb[i] = 1;
                                prev = c;
                            }
                            if (allSafe) pb[n] = 2;
                        }
                    }
                    if (allSafe) return breaks;
                    breaks.Clear();
                }

                // 无折叠字符且 1:1 字素：直接写入 breaks，省去 raw 缓冲清零与整块拷贝
                var eDirect = TextSegmenter.EnumerateLineBreaks(t, _style.LineBreak);
                while (eDirect.MoveNext())
                {
                    var o = eDirect.Current;
                    breaks[o.Position] = o.IsMandatory ? (byte)2 : (byte)1;
                }
                breaks[0] = 0;
            }
        }
        else
        {
            var raw = BuildScratch.Take(ref scratch.RawBreaks, n + 1);
            // 强制断点总是取自原文（它们只出现在保留下来的换行符之后，折叠字符不影响）
            var e = TextSegmenter.EnumerateLineBreaks(t, _style.LineBreak);
            while (e.MoveNext())
            {
                var o = e.Current;
                if (o.IsMandatory) raw[o.Position] = 2;
                else if (removedCount == 0) raw[o.Position] = 1;
            }
            if (removedCount > 0)
            {
                // 可选断点取自压缩文本。折叠字符都是 BMP 的空白 / 换行，删去它们不会拆开代理对
                int m = n - removedCount;
                var kept = new char[m];
                var map = new int[m];   // 压缩文本中的位置 → 原文位置：断点落在下一个保留字符之前，折叠字符归上一行
                for (int i = 0, j = 0; i < n; i++)
                {
                    if ((flags[i] & CharFlags.Removed) != 0) continue;
                    kept[j] = t[i];
                    map[j++] = i;
                }
                var ek = TextSegmenter.EnumerateLineBreaks(kept, _style.LineBreak);
                while (ek.MoveNext())
                {
                    var o = ek.Current;
                    if (!o.IsMandatory && o.Position < m && raw[map[o.Position]] == 0) raw[map[o.Position]] = 1;
                }
            }

            breaks = BuildScratch.Take(ref scratch.Breaks, n + 1);
            if (graphemes.Length == n + 1)
            {
                // 每个 UTF-16 位置都是字素簇边界：直接整块复制原始断点
                raw.CopyTo(breaks);
                breaks[0] = 0;
            }
            else
            {
                // 只保留字素簇边界上的机会（强制断点若落在簇内则推迟到簇尾）
                int gi = 0;
                byte pendingMandatory = 0;
                for (int p = 1; p <= n; p++)
                {
                    while (gi < graphemes.Length && graphemes[gi] < p) gi++;
                    bool boundary = gi < graphemes.Length && graphemes[gi] == p;
                    if (raw[p] == 2) pendingMandatory = 2;
                    if (!boundary) continue;
                    breaks[p] = Math.Max(raw[p], pendingMandatory);
                    pendingMandatory = 0;
                }
            }
        }

        if (wb != WordBreak.Normal || breakSpaces)
        {
            // before：p 之前最后一个未折叠的码点（按位置递增维护，整体线性）
            int before = -1, scanned = 0;
            for (int g = 1; g < graphemes.Length - 1; g++)
            {
                int p = graphemes[g];
                while (scanned < p)
                {
                    int cp = CodePoint.Decode(t, scanned, out int len);
                    if ((flags[scanned] & CharFlags.Removed) == 0) before = cp;
                    scanned += len;
                }
                // 折叠字符之前不是断点（断点已映射到其后的保留字符之前）
                if (breaks[p] == 2 || before < 0 || (flags[p] & CharFlags.Removed) != 0) continue;
                int after = CodePoint.Decode(t, p);
                if (breakSpaces && IsHangableSpace(before))
                {
                    breaks[p] = 1;
                    continue;
                }
                bool letters = IsLetterOrNumber(UnicodeData.GetGeneralCategory(before)) && IsLetterOrNumber(UnicodeData.GetGeneralCategory(after));
                if (wb == WordBreak.BreakAll && letters) breaks[p] = 1;
                else if (wb == WordBreak.KeepAll && letters) breaks[p] = 0;
            }
        }
        return breaks;
    }

    // ------------------------------------------------------------------ 双向

    unsafe byte[]? ResolveBidi(out int[]? paraStarts, out byte[]? paraLevels, out byte singleParaLevel)
    {
        var t = TextSpanOf(_text);
        int n = t.Length;
        var direction = _style.Direction switch
        {
            ParagraphDirection.RightToLeft => BidiDirection.RightToLeft,
            ParagraphDirection.LeftToRight => BidiDirection.LeftToRight,
            _ => BidiDirection.Auto,
        };

        // 单趟指针快速检测：非强制 RTL，且字符均位于 < 0x0590（拉丁 / 西里尔 / 希腊）或常规 CJK BMP 区间且不含段落分隔符时，
        // 既无需分配 _levels 数组，也无需二次扫描硬段落边界
        if (direction != BidiDirection.RightToLeft)
        {
            bool fastSingleLtr = true;
            fixed (char* p = t)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = p[i];
                    if (c < 0x20 || c == 0x85) { fastSingleLtr = false; break; }
                    if (c >= 0x0590 && !(c >= 0x2E80 && c <= 0x9FFF) && !(c >= 0xAC00 && c <= 0xD7AF)
                        && !(c >= 0x3000 && c <= 0x30FF) && !(c >= 0xFF00 && c <= 0xFFEF) && c != Zwsp)
                    {
                        fastSingleLtr = false;
                        break;
                    }
                }
            }
            if (fastSingleLtr)
            {
                paraStarts = null;
                paraLevels = null;
                singleParaLevel = 0;
                return null;
            }
        }

        bool needed = direction == BidiDirection.RightToLeft;
        for (int i = 0; i < n && !needed;)
        {
            int cp = CodePoint.Decode(t, i, out int len);
            i += len;
            if (cp < 0x0590) continue;   // 拉丁、希腊、西里尔等都是强 L 或中性
            switch (UnicodeData.GetBidiClass(cp))
            {
                case BidiClass.R:
                case BidiClass.AL:
                case BidiClass.AN:
                case BidiClass.RLE:
                case BidiClass.RLO:
                case BidiClass.RLI:
                case BidiClass.LRE:
                case BidiClass.LRO:
                case BidiClass.LRI:
                case BidiClass.FSI:
                    needed = true;
                    break;
            }
        }
        byte[]? levels = null;
        if (needed)
        {
            levels = new byte[n];
            BidiAlgorithm.ResolveLevels(t, direction, levels);
        }

        // 双向段落：以段落分隔符（B）结束。单段落（常见情况）不分配列表
        List<int>? starts = null;
        for (int i = 0; i < n;)
        {
            int cp = CodePoint.Decode(t, i, out int len);
            i += len;
            if (cp < 0x80 ? cp is not ('\n' or '\r' or 0x1C or 0x1D or 0x1E) : UnicodeData.GetBidiClass(cp) != BidiClass.B) continue;
            if (cp == '\r' && i < n && t[i] == '\n') i++;
            if (i < n)
            {
                starts ??= new List<int> { 0 };
                starts.Add(i);
            }
        }
        if (starts is null)
        {
            // 单段落（常见情况）：不分配 RichData，仅存 1 字节基础方向
            paraStarts = null;
            paraLevels = null;
            singleParaLevel = direction switch
            {
                BidiDirection.RightToLeft => 1,
                BidiDirection.LeftToRight => 0,
                _ when !needed => 0,
                _ => (byte)BidiAlgorithm.GetParagraphLevel(t.Slice(0, n), 0),
            };
            return levels;
        }
        paraStarts = starts.ToArray();
        paraLevels = new byte[paraStarts.Length];
        for (int p = 0; p < paraStarts.Length; p++)
        {
            paraLevels[p] = direction switch
            {
                BidiDirection.RightToLeft => 1,
                BidiDirection.LeftToRight => 0,
                _ when !needed => 0,
                _ => (byte)BidiAlgorithm.GetParagraphLevel(
                    t.Slice(paraStarts[p], (p + 1 < paraStarts.Length ? paraStarts[p + 1] : n) - paraStarts[p]), 0),
            };
        }
        singleParaLevel = paraLevels[0];
        return levels;
    }

    byte ParagraphLevelAt(int offset)
    {
        if (_rich?.ParaStarts is not { } starts) return _singleParaLevel;
        int i = Array.BinarySearch(starts, offset);
        if (i < 0) i = ~i - 1;
        return _rich.ParaLevels![Math.Max(0, i)];
    }

    /// <summary>段落基础方向是否为从右到左（第一个双向段落）。</summary>
    public bool IsRightToLeft => _singleParaLevel == 1;

    // ------------------------------------------------------------------ 整形文本

    /// <summary>整形文本。没有需要替换的字符（常见情况）时直接共享 <see cref="_text"/>（零分配）。</summary>
    object BuildShapeText(Span<CharFlags> flags)
    {
        var t = TextSpanOf(_text);
        int i = 0;
        while (i < t.Length && !NeedsShapeReplacement(t[i], i, flags)) i++;
        if (i == t.Length) return _text;
        var s = t.ToArray();
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\t') s[i] = ' ';
            else if (c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == '\u2028' || c == '\u2029') s[i] = Zwsp;
            else if ((LevelAt(i) & 1) != 0 && (flags[i] & CharFlags.Placeholder) == 0)
            {
                // UAX #9 L4：从右到左的镜像字符
                int m = MirrorAt(s, i, out int length);
                if (m >= 0) new Rune(m).EncodeToUtf16(s.AsSpan(i));
                i += length - 1;
            }
        }
        return s;
    }

    /// <summary>与 <see cref="BuildShapeText"/> 的替换条件一致：该字符在整形文本中是否与工作文本不同。</summary>
    bool NeedsShapeReplacement(char c, int i, Span<CharFlags> flags)
    {
        if (c == '\t' || c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == '\u2028' || c == '\u2029') return true;
        return (LevelAt(i) & 1) != 0 && (flags[i] & CharFlags.Placeholder) == 0 && MirrorAt(TextSpanOf(_text), i, out _) >= 0;
    }

    /// <summary>
    /// <paramref name="i"/> 处码点可以原位替换成的镜像码点；没有时返回 -1（见 <see cref="OpenTypeShaper.InPlaceMirror"/>）。
    /// </summary>
    static int MirrorAt(ReadOnlySpan<char> text, int i, out int length)
    {
        int cp = CodePoint.Decode(text, i, out length);
        return OpenTypeShaper.InPlaceMirror(cp);
    }

    // ------------------------------------------------------------------ 分段

    Item[] Itemize(ReadOnlySpan<int> graphemes, Span<int> charStyle, Span<CharFlags> flags, List<Item> items)
    {
        var t = TextSpanOf(_text);
        int n = t.Length;
        if (n == 0) return Array.Empty<Item>();
        var memo = CoverageMemo.Current;

        // 单样式纯 LTR 无占位 ASCII 快速路径（独立方法避免给通用循环引入 fixed 固定句柄与寄存器压力）
        if (_styles.Length == 1 && _placeholders.Length == 0 && _levels is null && graphemes.Length == n + 1
            && t[0] >= 0x20 && t[0] < 0x7F)
        {
            if (TryItemizeSingleAscii(t, memo) is { } fastItems) return fastItems;
        }

        int placeholderCursor = 0;
        Item cur = default;
        bool open = false;
        FontFace? prevFace = null;
        int prevStyle = -1;
        // 字形覆盖缓存是线程内共用的（见 CoverageMemo）；缺字回退结果按段落记忆，只有真正回退时才分配
        Dictionary<long, FontFace?>? fallbacks = null;
        for (int g = 0; g + 1 < graphemes.Length; g++)
        {
            int s = graphemes[g], e = graphemes[g + 1];
            int style = charStyle[s];
            byte level = LevelAt(s);
            if ((flags[s] & CharFlags.Placeholder) != 0)
            {
                while (placeholderCursor < _placeholders.Length && _placeholders[placeholderCursor].Offset < s) placeholderCursor++;
                if (open) items.Add(cur);
                items.Add(new Item { Start = s, End = e, Level = level, Script = Script.Common, Style = style, Placeholder = placeholderCursor });
                open = false;
                continue;
            }

            var info = _styles[style];
            var clusterScript = ClusterScript(t, s, e, out int firstReal);
            var face = ChooseFace(t, s, e, style, info, style == prevStyle ? prevFace : null, memo, ref fallbacks);
            prevFace = face;
            prevStyle = style;

            bool split = !open || cur.Style != style || cur.Level != level || !ReferenceEquals(cur.Face, face);
            if (!split && clusterScript != Script.Common)
            {
                if (cur.Script == Script.Common) cur.Script = clusterScript;
                else if (cur.Script != clusterScript && !UnicodeData.HasScript(firstReal, cur.Script)) split = true;
            }
            if (split)
            {
                if (open) items.Add(cur);
                cur = new Item { Start = s, End = e, Level = level, Script = clusterScript, Style = style, Face = face, Placeholder = -1 };
                open = true;
            }
            else cur.End = e;
        }
        if (open) items.Add(cur);

        var array = items.ToArray();
        for (int i = 0; i < array.Length; i++)
        {
            ref var it = ref array[i];
            if (it.Placeholder >= 0) continue;
            var info = _styles[it.Style];
            it.Variation = ReferenceEquals(it.Face, info.Primary) ? info.PrimaryVariation : ResolveVariation(it.Face!, info.Style);
            ComputeVerticalMetrics(info, it.Face!, it.Variation, out it.Above, out it.Below);
            // vertical-align 的基线偏移：行内盒整体上移 / 下移，行盒的上、下延伸随之变化
            float shift = TextStyle.Sanitize(info.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
            if (shift != 0)
            {
                it.Above += shift;
                it.Below -= shift;
            }
            it.Synthetic = ComputeSyntheticFlags(it.Face!, info.Style, it.Variation);
        }
        return array;
    }

    unsafe Item[]? TryItemizeSingleAscii(ReadOnlySpan<char> t, CoverageMemo memo)
    {
        int n = t.Length;
        var info0 = _styles[0];
        var primary = info0.Primary;
        memo.GetAsciiMask(primary, out ulong maskLo, out ulong maskHi);
        bool hasLatin = false;
        fixed (char* pt = t)
        {
            for (int i = 0; i < n; i++)
            {
                char c = pt[i];
                if ((uint)(c - 0x20) >= (0x7F - 0x20)) return null;
                ulong bit = c < 64 ? ((maskLo >> c) & 1UL) : ((maskHi >> (c - 64)) & 1UL);
                if (bit == 0) return null;
                if ((uint)(c - 'A') <= 25u || (uint)(c - 'a') <= 25u) hasLatin = true;
            }
        }
        var single = new Item
        {
            Start = 0,
            End = n,
            Level = 0,
            Script = hasLatin ? Script.Latin : Script.Common,
            Style = 0,
            Face = primary,
            Variation = info0.PrimaryVariation,
            Placeholder = -1,
        };
        ComputeVerticalMetrics(info0, primary, single.Variation, out single.Above, out single.Below);
        float shift = TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
        if (shift != 0)
        {
            single.Above += shift;
            single.Below -= shift;
        }
        single.Synthetic = ComputeSyntheticFlags(primary, info0.Style, single.Variation);
        return new[] { single };
    }

    /// <summary>簇的文字：第一个不是 Common / Inherited / Unknown 的码点的文字；没有时为 Common。</summary>
    static Script ClusterScript(ReadOnlySpan<char> t, int s, int e, out int firstReal)
    {
        if (e == s + 1)
        {
            char c = t[s];
            if (c < 0x80)
            {
                if ((uint)(c - 'A') <= 25u || (uint)(c - 'a') <= 25u)
                {
                    firstReal = c;
                    return Script.Latin;
                }
                firstReal = 0;
                return Script.Common;
            }
            if ((uint)(c - 0x4E00) <= (0x9FFF - 0x4E00))
            {
                firstReal = c;
                return Script.Han;
            }
            if (!char.IsSurrogate(c))
            {
                var sc = UnicodeData.GetScript(c);
                if (sc != Script.Common && sc != Script.Inherited && sc != Script.Unknown)
                {
                    firstReal = c;
                    return sc;
                }
                firstReal = 0;
                return Script.Common;
            }
        }
        for (int i = s; i < e;)
        {
            int cp = CodePoint.Decode(t, i, out int len);
            i += len;
            var sc = UnicodeData.GetScript(cp);
            if (sc != Script.Common && sc != Script.Inherited && sc != Script.Unknown)
            {
                firstReal = cp;
                return sc;
            }
        }
        firstReal = 0;
        return Script.Common;
    }

    /// <summary>
    /// 为一个字素簇选择字型：主字型 → 前一个簇的（回退）字型 → <see cref="FontManager.Fallback"/>；整个簇使用同一个字型。
    /// 带表现形式选择符（U+FE0F / U+FE0E）、默认彩色表现（Emoji_Presentation=Yes）或肤色修饰序列的 emoji 簇优先选用对应字型。
    /// 没有需要字形的码点（零宽、控制字符）时沿用前一个簇的字型，避免无谓地切分 run。
    /// </summary>
    FontFace ChooseFace(ReadOnlySpan<char> t, int s, int e, int style, StyleInfo info, FontFace? prev, CoverageMemo memo, ref Dictionary<long, FontFace?>? fallbacks)
    {
        var primary = info.Primary;
        int first = -1;
        // BMP 内 Emoji_Presentation=Yes 全部位于 U+231A..U+2B55（留余量至 U+3299，避开 ASCII / 拉丁 / 阿拉伯 / CJK 汉字热路径）
        if ((e - s > 1 || (uint)(t[s] - 0x231A) <= (0x3299 - 0x231A)) && PresentationOf(t, s, e) is var presentation && presentation != 0
            && ChoosePresentationFace(t, s, e, style, info, prev, memo, presentation > 0, ref fallbacks) is { } presented)
            return presented;
        if (Covers(primary, t, s, e, ref first, memo)) return first < 0 && prev != null ? prev : primary;
        if (prev != null && !ReferenceEquals(prev, primary) && Covers(prev, t, s, e, ref first, memo)) return prev;
        // 回退结果按（样式、码点）记忆：缺字的长文本不必为每个簇都查询字体管理器
        long key = ((long)style << 21) | (uint)first;
        fallbacks ??= new Dictionary<long, FontFace?>();
        if (!fallbacks.TryGetValue(key, out var fallback))
            fallbacks[key] = fallback = _engine.Fonts.Fallback(first, info.Query, info.Style.Locale);
        return fallback ?? primary;
    }

    /// <summary>
    /// 簇请求的表现形式（UTS #51）：基字符是 emoji 且带 U+FE0F 时为 1，带 U+FE0E 时为 −1；
    /// 无显式选择符时，Emoji_Presentation=Yes 或带肤色修饰符的 emoji 默认为 1，其余为 0。
    /// </summary>
    static int PresentationOf(ReadOnlySpan<char> t, int s, int e)
    {
        int cp = CodePoint.Decode(t, s, out int len);
        // 选择符或肤色修饰符紧跟在基字符之后；ZWJ 序列以第一个成员为准
        int next = s + len;
        if (next < e)
        {
            char selector = t[next];
            if (selector is '\uFE0F' or '\uFE0E')
                return UnicodeData.IsEmoji(cp) ? (selector == '\uFE0F' ? 1 : -1) : 0;
            if (UnicodeData.IsEmojiModifierBase(cp) && UnicodeData.IsEmojiModifier(CodePoint.Decode(t, next, out _)))
                return 1;
        }
        return UnicodeData.IsEmojiPresentation(cp) ? 1 : 0;
    }

    /// <summary>表现形式相符且覆盖整个簇的字型：前一个簇的字型 → 主字型 → 按表现形式回退。没有时返回 null，按普通规则选择。</summary>
    FontFace? ChoosePresentationFace(ReadOnlySpan<char> t, int s, int e, int style, StyleInfo info, FontFace? prev, CoverageMemo memo,
        bool emoji, ref Dictionary<long, FontFace?>? fallbacks)
    {
        int first = -1;
        if (Covers(info.Primary, t, s, e, ref first, memo) && FontCollection.IsColorFace(info.Primary) == emoji) return info.Primary;
        if (prev != null && !ReferenceEquals(prev, info.Primary) && Covers(prev, t, s, e, ref first, memo) && FontCollection.IsColorFace(prev) == emoji) return prev;
        long key = ((long)style << 21) | (uint)first | (emoji ? 1L << 61 : 1L << 60);
        fallbacks ??= new Dictionary<long, FontFace?>();
        if (!fallbacks.TryGetValue(key, out var face))
            fallbacks[key] = face = _engine.Fonts.FallbackPresentation(first, info.Query, info.Style.Locale, emoji);
        return face != null && Covers(face, t, s, e, ref first, memo) ? face : null;
    }

    static bool Covers(FontFace face, ReadOnlySpan<char> t, int s, int e, ref int firstSignificant, CoverageMemo? memo = null)
    {
        if (e == s + 1)
        {
            char c = t[s];
            if ((uint)(c - 0x20) < (0x7F - 0x20))
            {
                if (firstSignificant < 0) firstSignificant = c;
                return memo?.HasGlyph(face, c) ?? face.TryGetGlyph(c, out _);
            }
            if (!char.IsSurrogate(c))
            {
                if (!IsSignificant(c)) return true;
                if (firstSignificant < 0) firstSignificant = c;
                return memo?.HasGlyph(face, c) ?? face.TryGetGlyph(c, out _);
            }
        }
        for (int i = s; i < e;)
        {
            int cp = CodePoint.Decode(t, i, out int len);
            i += len;
            if (!IsSignificant(cp)) continue;
            if (firstSignificant < 0) firstSignificant = cp;
            if (!(memo?.HasGlyph(face, cp) ?? face.TryGetGlyph(cp, out _))) return false;
        }
        return true;
    }

    /// <summary>
    /// 分段时的字形覆盖查询缓存（直接映射，按码点低位索引，每线程一份）：段落内与段落之间的字符大量重复，避免反复查 cmap。
    /// 同时为每个字型惰性维护 128 位 ASCII 覆盖位掩码（16 字节），ASCII 字符单指令判定覆盖。
    /// </summary>
    sealed class CoverageMemo
    {
        const int Size = 1024;
        const int Mask = Size - 1;
        const int AsciiFaceSlots = 8;

        struct AsciiMaskEntry
        {
            public FontFace? Face;
            public ulong Lo, Hi;
        }

        readonly int[] _cp = new int[Size];
        readonly FontFace?[] _face = new FontFace?[Size];
        readonly bool[] _has = new bool[Size];
        readonly AsciiMaskEntry[] _asciiFaces = new AsciiMaskEntry[AsciiFaceSlots];
        int _asciiNext;

        [ThreadStatic] static CoverageMemo? t_current;

        public static CoverageMemo Current => t_current ??= new CoverageMemo();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetAsciiMask(FontFace face, out ulong lo, out ulong hi)
        {
            var arr = _asciiFaces;
            if (ReferenceEquals(arr[0].Face, face))
            {
                lo = arr[0].Lo; hi = arr[0].Hi;
                return;
            }
            for (int i = 1; i < AsciiFaceSlots; i++)
            {
                if (ReferenceEquals(arr[i].Face, face))
                {
                    var hit = arr[i];
                    arr[i] = arr[0];
                    arr[0] = hit;
                    lo = hit.Lo; hi = hit.Hi;
                    return;
                }
            }
            lo = 0; hi = 0;
            for (int c = 0x20; c < 64; c++)
                if (face.TryGetGlyph(c, out _)) lo |= 1UL << c;
            for (int c = 64; c < 0x7F; c++)
                if (face.TryGetGlyph(c, out _)) hi |= 1UL << (c - 64);
            int dst = 1 + (_asciiNext++ % (AsciiFaceSlots - 1));
            arr[dst] = arr[0];
            arr[0] = new AsciiMaskEntry { Face = face, Lo = lo, Hi = hi };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasGlyph(FontFace face, int cp)
        {
            // 同时混入码点与字型句柄哈希，消除两类 100% 冲突：
            // 1) 主字体与回退字体对同一非拉丁码点交替查询时的乒乓驱逐；
            // 2) 阿拉伯文 (0x0620..0x064A) 与 ASCII (0x20..0x4A) 模 512 同余冲突。
            uint h = unchecked((uint)cp * 2654435761u ^ (uint)RuntimeHelpers.GetHashCode(face) * 2246822519u);
            int slot = (int)(h >> 22) & Mask;
            if (_cp[slot] == cp && ReferenceEquals(_face[slot], face)) return _has[slot];
            bool has = face.TryGetGlyph(cp, out _);
            _cp[slot] = cp;
            _face[slot] = face;
            _has[slot] = has;
            return has;
        }
    }

    /// <summary>需要字形的码点：不是默认可忽略字符、控制符或换行符。</summary>
    static bool IsSignificant(int cp)
    {
        if (cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029) return false;
        if ((uint)(cp - 0xD800) <= 0x7FF) return true;
        return !BasicTextShaper.IsDefaultIgnorable(cp);
    }

    // ------------------------------------------------------------------ 整形与字素单元

    void BuildPiecesAndUnits(ReadOnlySpan<int> graphemes, ReadOnlySpan<byte> breaks, List<Piece> pieces, out Piece[] piecesOut, out Unit[] unitsOut)
    {
        var units = new Unit[Math.Max(0, graphemes.Length - 1)];
        int unitCount = 0;
        int gi = 0;
        var shapeMemory = TextMemoryOf(_shapeText);
        var unitOfChar = _unitOfChar;
        for (int ii = 0; ii < _items.Length; ii++)
        {
            ref readonly var item = ref _items[ii];
            int p = item.Start;
            bool joining = item.Placeholder < 0 && Shaping.ShapePlan.KindOf(item.Script) == Shaping.ScriptShaperKind.Arabic;
            bool cjkChunk = item.Placeholder < 0 && unitOfChar is null
                && item.Script is Script.Han or Script.Hiragana or Script.Katakana or Script.Hangul;
            while (p < item.End)
            {
                int q = p + 1;
                if (item.Placeholder < 0)
                {
                    if (cjkChunk)
                    {
                        // 中日韩文字符间几乎处处允许软断行：合并连续软断点成不超过 64 字符的块统一整形与缓存（<= ShapeCache.MaxWordLength），
                        // 不拆开不可断片段、不跨越强制断点，且每个单元的 BreakAfter 标志仍精确按 breaks[units[k].End] 保留。
                        int limit = Math.Min(item.End, p + 64);
                        int lastBreak = -1;
                        while (q < item.End)
                        {
                            byte b = breaks[q];
                            if (b == 2) break;
                            if (b == 1)
                            {
                                if (q > limit && lastBreak > p) { q = lastBreak; break; }
                                lastBreak = q;
                                if (q == limit) break;
                            }
                            q++;
                        }
                    }
                    else
                    {
                        while (q < item.End && breaks[q] == 0) q++;
                    }
                }
                else q = item.End;
                var piece = new Piece { Start = p, End = q, Item = ii };
                var info = _styles[item.Style];
                if (item.Placeholder < 0)
                {
                    // 阿拉伯式连写的文字：词可能被样式变化或断行机会切开，连写形式取决于两侧相邻的字符
                    ReadOnlySpan<char> before = default, after = default;
                    if (joining)
                    {
                        before = ContextBefore(p);
                        after = ContextAfter(q);
                    }
                    piece.Run = _engine.ShapeWord(shapeMemory.Slice(p, q - p), item.Face!, info.Size, (item.Level & 1) != 0,
                        item.Script, info.Style.Locale, item.Variation, info.Features, before, after);
                }
                int pieceIndex = pieces.Count;
                pieces.Add(piece);

                // 字素单元
                int firstUnit = unitCount;
                if (unitOfChar is null)
                {
                    while (unitCount < q)
                    {
                        units[unitCount] = new Unit { Start = unitCount, End = unitCount + 1, Piece = pieceIndex };
                        unitCount++;
                    }
                    gi = unitCount;
                }
                else
                {
                    while (gi + 1 < graphemes.Length && graphemes[gi] < q)
                    {
                        int us = graphemes[gi], ue = graphemes[gi + 1];
                        units[unitCount] = new Unit { Start = us, End = ue, Piece = pieceIndex };
                        for (int c = us; c < ue; c++) unitOfChar[c] = unitCount;
                        unitCount++;
                        gi++;
                    }
                }

                if (piece.Run is { } run)
                {
                    AssignGlyphs(units, firstUnit, unitCount, run, p, q, item.Variation);
                }

                for (int k = firstUnit; k < unitCount; k++)
                {
                    FinishUnit(ref units[k], item, info);
                    byte brk = breaks[units[k].End];
                    if (brk != 0)
                        units[k].Flags |= brk == 2 ? (UnitFlags.BreakAfter | UnitFlags.MandatoryBreakAfter) : UnitFlags.BreakAfter;
                }
                if (pieceIndex > 0 && firstUnit > 0) KernAcrossPieces(pieces, pieceIndex, units, firstUnit, item, info);
                p = q;
            }
        }
        piecesOut = pieces.ToArray();
        unitsOut = units;
    }

    /// <summary>
    /// 字形 → 单元：把 <paramref name="run"/>（整形范围 [<paramref name="p"/>, <paramref name="q"/>)）的字形与前进量分给单元
    /// [<paramref name="firstUnit"/>, <paramref name="endUnit"/>)（它们的字形与前进量须为空）。簇值在逻辑顺序中单调（OpenType 整形器按单调字素簇合并）；
    /// 遇到不单调的簇值（重排）时并入前一个单元，保证每个单元的字形在整形结果中连续。
    /// </summary>
    void AssignGlyphs(Unit[] units, int firstUnit, int endUnit, ShapedRun run, int p, int q, in FontVariation variation)
    {
        var unitOfChar = _unitOfChar;
        var clusters = run.Clusters;
        var advances = run.Advances;
        bool rtl = run.RightToLeft;
        int prevUnit = -1;
        int populated = 0;
        for (int j = 0; j < clusters.Length; j++)
        {
            int c = p + clusters[j];
            if (c < p) c = p;
            else if (c >= q) c = q - 1;
            int ui = unitOfChar is null ? c : unitOfChar[c];
            if (prevUnit >= 0 && (rtl ? ui > prevUnit : ui < prevUnit)) ui = prevUnit;
            prevUnit = ui;
            ref var u = ref units[ui];
            if (u.GlyphCount == 0) { u.GlyphStart = j; populated++; }
            u.GlyphCount = (ushort)Math.Min(ushort.MaxValue, j - u.GlyphStart + 1);
            u.Advance += advances[j].X;
        }
        if (populated < endUnit - firstUnit) DistributeLigatures(units, firstUnit, endUnit, run, variation);
    }

    /// <summary>
    /// 整形上下文：<paramref name="index"/> 之前最多 <see cref="Shaping.ArabicShaping.ContextLength"/> 个码点（不拆开代理对）。
    /// 遇到整形文本中被替换为 ZWSP 的字符（控制符、换行、折叠的空白）即停止：ZWSP 的连写类型是透明，不能让连写越过换行。
    /// </summary>
    ReadOnlySpan<char> ContextBefore(int index)
    {
        var t = TextSpanOf(_shapeText);
        int i = index;
        for (int k = 0; k < Shaping.ArabicShaping.ContextLength && i > 0 && !IsReplacedChar(t, i - 1); k++)
        {
            CodePoint.DecodeBefore(t, i, out int len);
            i -= len;
        }
        return t.Slice(i, index - i);
    }

    /// <summary>
    /// 整形上下文：<paramref name="index"/> 起最多 <see cref="Shaping.ArabicShaping.ContextLength"/> 个码点，规则同 <see cref="ContextBefore"/>；
    /// 词本身以被替换的字符结束时（强制断行在换行符之后）没有后文。
    /// </summary>
    ReadOnlySpan<char> ContextAfter(int index)
    {
        var t = TextSpanOf(_shapeText);
        if (index > 0 && IsReplacedChar(t, index - 1)) return default;
        int i = index;
        for (int k = 0; k < Shaping.ArabicShaping.ContextLength && i < t.Length && !IsReplacedChar(t, i); k++)
        {
            CodePoint.Decode(t, i, out int len);
            i += len;
        }
        return t.Slice(index, i - index);
    }

    bool IsReplacedChar(ReadOnlySpan<char> shapeSpan, int i) => shapeSpan[i] == Zwsp && SourceSpan[i] != Zwsp;

    /// <summary>
    /// 一个字形覆盖多个字素单元（连字，如 "ffi"）时，把它的前进量分给这些单元，使连字内部也有光标位置与命中区域：
    /// 字体在 GDEF LigCaretList 中给出了相应个数的插入点时按它们划分，否则平均分（与浏览器相同）。
    /// 字形归属于组内视觉上最左的单元：从左到右时是第一个，从右到左时是逻辑上最后一个（绘制时单元从左向右排列）。
    /// </summary>
    static void DistributeLigatures(Unit[] units, int first, int end, ShapedRun run, in FontVariation itemVariation)
    {
        bool rtl = run.RightToLeft;
        int k = first;
        while (k < end && units[k].GlyphCount == 0) k++;
        while (k < end)
        {
            int m = k + 1;
            while (m < end && units[m].GlyphCount == 0) m++;
            int g = m - k;
            if (g > 1)
            {
                float total = units[k].Advance;
                if (!TryApplyLigatureCarets(units, k, m, total, run, itemVariation))
                {
                    float each = total / g;
                    for (int i = k; i < m; i++) units[i].Advance = each;
                }
                if (rtl)
                {
                    units[m - 1].GlyphStart = units[k].GlyphStart;
                    units[m - 1].GlyphCount = units[k].GlyphCount;
                    units[k].GlyphCount = 0;
                }
            }
            k = m;
        }
    }

    /// <summary>
    /// 按字体给出的连字插入点把 <paramref name="total"/> 分给单元 [<paramref name="first"/>, <paramref name="end"/>)；
    /// 没有、个数不符或位置不严格递增（单元宽度会不为正）时返回 false。
    /// </summary>
    static bool TryApplyLigatureCarets(Unit[] units, int first, int end, float total, ShapedRun run, in FontVariation itemVariation)
    {
        int g = end - first;
        if (g > 32) return false;
        OpenType.OpenTypeFace? face;
        FontVariation variation;
        if (run.Face is OpenType.OpenTypeFace ot)
        {
            face = ot;
            variation = itemVariation;
        }
        else if (run.Face is VariedFontFace vf)
        {
            face = vf.Inner;
            variation = itemVariation.IsDefault ? vf.Variation : itemVariation;
        }
        else return false;
        if (face.LayoutData.Gdef is not { HasLigatureCarets: true } gdef) return false;
        float[]? varScalars = variation.IsDefault ? null : face.LayoutData.GetGdefVariationScalars(face.GetInstance(variation));
        Span<short> carets = stackalloc short[g - 1];
        ref readonly var owner = ref units[first];
        float scale = face.Metrics.GetScale(run.Size), origin = 0;
        for (int j = owner.GlyphStart; j < owner.GlyphStart + owner.GlyphCount; j++)
        {
            if (!gdef.TryGetLigatureCarets(run.Glyphs[j], carets, varScalars))
            {
                origin += run.Advances[j].X;
                continue;
            }
            origin += run.Offsets[j].X;
            float prev = 0;
            for (int i = 0; i < g; i++)
            {
                float next = i < g - 1 ? origin + carets[i] * scale : total;
                if (!(next > prev)) return false;
                prev = next;
            }
            prev = 0;
            for (int i = 0; i < g; i++)
            {
                float next = i < g - 1 ? origin + carets[i] * scale : total;
                units[run.RightToLeft ? end - 1 - i : first + i].Advance = next - prev;
                prev = next;
            }
            return true;
        }
        return false;
    }

    /// <summary>单元 <paramref name="u"/> 之前的边界是否落在一个字形内部（连字等一个字形覆盖多个字素单元的情形）：在这里切开会使字形与宽度不符。</summary>
    bool IsInsideGlyph(int u)
    {
        if (u <= 0 || u >= _unitCount) return false;
        ref readonly var a = ref _units[u - 1];
        ref readonly var b = ref _units[u];
        return a.Piece == b.Piece && _pieces[a.Piece].Run is { } run && (run.RightToLeft ? a : b).GlyphCount == 0;
    }

    /// <summary>从 <paramref name="u"/> 开始、不切开字形的最小一组单元的末端（不超过 <paramref name="limit"/>）。</summary>
    int GlyphGroupEnd(int u, int limit)
    {
        u++;
        while (u < limit && IsInsideGlyph(u)) u++;
        return u;
    }

    /// <summary>
    /// 跨词字距：词分别整形（并经缓存复用），相邻两个词在同一 run 中时，把边界两侧字形之间的成对调整（GPOS 'kern' 或 'kern' 表）
    /// 加到视觉上左侧的单元（只处理从左到右；见 <see cref="TextShaper.GetBoundaryKerning"/>）。
    /// </summary>
    void KernAcrossPieces(List<Piece> pieces, int pieceIndex, Unit[] units, int firstUnit, in Item item, StyleInfo info)
    {
        if ((item.Level & 1) != 0) return;
        if (item.Face is OpenType.OpenTypeFace otf && !otf.LayoutData.MayHaveKerning) return;
        var prev = pieces[pieceIndex - 1];
        var cur = pieces[pieceIndex];
        if (prev.Item != cur.Item || prev.Run is not { } a || cur.Run is not { } b) return;
        int ia = a.Count - 1;
        while (ia >= 0 && (a.Flags[ia] & GlyphFlags.Hidden) != 0) ia--;
        int ib = 0;
        while (ib < b.Count && (b.Flags[ib] & GlyphFlags.Hidden) != 0) ib++;
        if (ia < 0 || ib >= b.Count) return;
        ref var last = ref units[firstUnit - 1];
        if ((last.Flags & UnitFlags.Removed) != 0) return;
        float k = _engine.GetBoundaryKerning(item.Face!, info.Size, false, item.Script, info.Style.Locale, item.Variation, info.Features,
            a.Glyphs[ia], b.Glyphs[ib]);
        if (k != 0) last.Advance += k;
    }

    void FinishUnit(ref Unit u, in Item item, StyleInfo info)
    {
        var t = TextSpanOf(_text);
        int cp = CodePoint.Decode(t, u.Start);
        int last = CodePoint.DecodeBefore(t, u.End, out _);
        UnitFlags f = 0;
        if (item.Placeholder >= 0)
        {
            u.Advance = _placeholders[item.Placeholder].Style.Width;
            u.Flags = UnitFlags.Placeholder;
            return;
        }
        if (cp > 0x20 && cp < 0x7F && u.End - u.Start == 1)
        {
            // 可打印 ASCII：没有任何特殊标志
            u.Flags = 0;
            u.Advance += info.LetterSpacing;
            return;
        }
        if ((uint)(cp - 0x4E00) <= (0x9FFF - 0x4E00) && u.End - u.Start == 1)
        {
            // 基本汉字区块（UAX #11 全部为 Wide，无 SpaceSeparator / 换行 / 控制字符）
            u.Flags = UnitFlags.Cjk;
            u.Advance += info.LetterSpacing;
            return;
        }
        if (IsHardBreakChar(last)) f |= UnitFlags.HardBreak | UnitFlags.Removed;
        else if (cp == Zwsp && SourceSpan[u.Start] != Zwsp) f |= UnitFlags.Removed;          // 折叠掉的空白
        else if (cp < 0x20 && cp != '\t' || cp >= 0x7F && cp <= 0x9F) f |= UnitFlags.Removed;   // 控制字符

        var ws = _style.WhiteSpace;
        if ((f & UnitFlags.Removed) != 0) f |= UnitFlags.Hang;
        else
        {
            if (ws != WhiteSpace.Pre && ws != WhiteSpace.BreakSpaces && (IsHangableSpace(cp) || IsBidiControl(cp))) f |= UnitFlags.Hang;
            if (IsWordSeparator(cp)) f |= UnitFlags.Space;
            else
            {
                var w = UnicodeData.GetEastAsianWidth(cp);
                if ((w == EastAsianWidth.Wide || w == EastAsianWidth.Fullwidth) && UnicodeData.GetGeneralCategory(cp) != GeneralCategory.SpaceSeparator)
                    f |= UnitFlags.Cjk;
            }
        }
        u.Flags = f;
        if ((f & UnitFlags.Removed) != 0)
            u.Advance = 0;
        else
        {
            // 保留的制表符（不折叠空白时）：tab-size 个空格宽（整形时按空格整形）或给定长度
            if (cp == '\t' && !_style.CollapsesSpaces)
                u.Advance = _style.TabSizeIsLength ? TextStyle.Sanitize(_style.TabSize, 0, MaxFiniteWidth)
                    : u.Advance * TextStyle.Sanitize(_style.TabSize, 0, 1000);
            u.Advance += info.LetterSpacing;
            if ((f & UnitFlags.Space) != 0) u.Advance += info.WordSpacing;
        }
    }

    /// <summary>双向控制符（嵌入、覆盖与隔离）：不可见，不应让它挡住前面的空白在行尾悬挂。</summary>
    static bool IsBidiControl(int cp) => cp is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069;

    /// <summary>行尾可悬挂的空白：制表符与非不换行的空格分隔符（CSS Text 3 §4.1.3）。</summary>
    static bool IsHangableSpace(int cp) =>
        cp == '\t' || (UnicodeData.GetGeneralCategory(cp) == GeneralCategory.SpaceSeparator && cp != 0xA0 && cp != 0x2007 && cp != 0x202F);

    /// <summary>CSS 词分隔符（word-spacing 与两端对齐作用于它们）。</summary>
    static bool IsWordSeparator(int cp) =>
        cp == ' ' || cp == 0xA0 || cp == 0x1361 || cp == 0x10100 || cp == 0x10101 || cp == 0x1039F || cp == 0x1091F;

    Segment[] BuildSegments()
    {
        // 先数出段数再填写（只分配结果数组）：断行段在单元上的划分只取决于断行机会
        int unitCount = _unitCount;
        int count = 0;
        for (int u = 0; u < unitCount; u++)
            if ((_units[u].Flags & UnitFlags.BreakAfter) != 0 || u + 1 == unitCount) count++;
        var result = count == 0 ? Array.Empty<Segment>() : new Segment[count];
        int start = 0, k = 0;
        float width = 0;
        for (int u = 0; u < unitCount; u++)
        {
            // 行内盒的起止间距胶合在单元上：计入段宽，但不悬挂（悬挂宽度只算单元自身的前进量）
            width += Outer(u);
            var uf = _units[u].Flags;
            if ((uf & UnitFlags.BreakAfter) == 0 && u + 1 < unitCount) continue;
            int hangStart = u + 1;
            float hang = 0;
            while (hangStart > start && (_units[hangStart - 1].Flags & UnitFlags.Hang) != 0)
            {
                hangStart--;
                hang += _units[hangStart].Advance;
            }
            result[k++] = new Segment { UnitStart = start, UnitEnd = u + 1, HangStart = hangStart, Width = width, Hang = hang, Mandatory = (uf & (UnitFlags.MandatoryBreakAfter | UnitFlags.HardBreak)) != 0 };
            start = u + 1;
            width = 0;
        }
        return result;
    }

    /// <summary>单元宽度（含胶合的起止间距）的区间和（前缀和，O(1)；首次调用时建立，存于按需分配的 <see cref="_layoutExtras"/>）。</summary>
    float PrefixSum(int from, int to)
    {
        var ex = Extras;
        var p = ex.Prefix;
        if (p is null)
        {
            p = new double[_unitCount + 1];
            for (int i = 0; i < _unitCount; i++) p[i + 1] = p[i] + Outer(i);
            ex.Prefix = p;
        }
        return (float)(p[to] - p[from]);
    }

    /// <summary>单元自身前进量（不含起止间距）的区间和：悬挂宽度用它（间距不悬挂）。没有间距时与 <see cref="PrefixSum"/> 相同。</summary>
    float GlyphPrefixSum(int from, int to)
    {
        if (_edgeBefore is null) return PrefixSum(from, to);
        var ex = Extras;
        var p = ex.GlyphPrefix;
        if (p is null)
        {
            p = new double[_unitCount + 1];
            for (int i = 0; i < _unitCount; i++) p[i + 1] = p[i] + _units[i].Advance;
            ex.GlyphPrefix = p;
        }
        return (float)(p[to] - p[from]);
    }

    /// <summary>单元自身前进量之和（不含起止间距）。</summary>
    float SumAdvance(int from, int to)
    {
        float w = 0;
        for (int u = from; u < to; u++) w += _units[u].Advance;
        return w;
    }

    /// <summary>单元宽度之和（含胶合的起止间距）。没有间距时与 <see cref="SumAdvance"/> 相同。</summary>
    float SumOuter(int from, int to)
    {
        if (_edgeBefore is null) return SumAdvance(from, to);
        float w = 0;
        for (int u = from; u < to; u++) w += Outer(u);
        return w;
    }

    // ------------------------------------------------------------------ 固有宽度

    float _minIntrinsic = float.NaN, _maxIntrinsic = float.NaN;

    /// <summary>最小固有宽度（min-content）：最宽的不可断开片段（不含其后悬挂的空白）。不触发断行。</summary>
    public float MinIntrinsicWidth
    {
        get
        {
            if (float.IsNaN(_minIntrinsic))
            {
                float m = 0;
                if (!_style.Wraps) m = MaxIntrinsicWidth;
                else if (_style.OverflowWrap == OverflowWrap.Anywhere)
                {
                    if (_edgeBefore is null)
                    {
                        for (int i = 0; i < _unitCount;)
                        {
                            float w = 0;
                            for (int e = GlyphGroupEnd(i, _unitCount); i < e; i++)
                                if ((_units[i].Flags & UnitFlags.Hang) == 0) w += _units[i].Advance;
                            m = Math.Max(m, w);
                        }
                    }
                    else
                        for (int i = 0; i < _unitCount;)
                        {
                            float w = 0;
                            for (int e = GlyphGroupEnd(i, _unitCount); i < e; i++)
                                w += (_units[i].Flags & UnitFlags.Hang) == 0 ? Outer(i) : EdgesOf(i);
                            m = Math.Max(m, w);
                        }
                }
                else
                {
                    for (int i = 0; i < _segmentCount; i++)
                    {
                        ref readonly var s = ref _segments[i];
                        m = Math.Max(m, s.Width - s.Hang);
                    }
                }
                if (_edgeBefore is not null) m = Math.Max(m, TrailingEdges);
                _minIntrinsic = m + IntrinsicIndent;
            }
            return _minIntrinsic;
        }
    }

    /// <summary>固有宽度计入的缩进：只计长度部分的正缩进（百分比相对的可用宽度此时未知）。</summary>
    float IntrinsicIndent => Math.Max(0, TextStyle.Sanitize(_style.TextIndent, 0, MaxFiniteWidth));

    /// <summary>最大固有宽度（max-content）：不自动换行时最宽一行的宽度。不触发断行。</summary>
    public float MaxIntrinsicWidth
    {
        get
        {
            if (float.IsNaN(_maxIntrinsic))
            {
                float m = 0, w = 0;
                for (int i = 0; i < _segmentCount; i++)
                {
                    ref readonly var s = ref _segments[i];
                    if (s.Mandatory)
                    {
                        m = Math.Max(m, w + s.Width - s.Hang);
                        w = 0;
                    }
                    else w += s.Width;
                }
                // 文本末尾空行（空文本或以强制换行结束）上只有间距的行内盒
                if (_edgeBefore is not null) w += TrailingEdges;
                _maxIntrinsic = Math.Max(m, w) + IntrinsicIndent;
            }
            return _maxIntrinsic;
        }
    }
}
