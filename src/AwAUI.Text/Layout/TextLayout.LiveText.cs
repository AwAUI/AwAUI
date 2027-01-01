using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Text.Shaping;
using AwAUI.Unicode;

namespace AwAUI.Text;

public sealed partial class TextLayout
{
    LiveAsciiShapeCache? _liveAsciiCache;
    // 纯合成只更新字符缓冲与槽。重录、命中测试或派生共享布局前，再按最后一帧的文本同步段落。
    bool _pendingLiveText;

    /// <summary>
    /// 尝试把当前已排版的单行、单 run、纯色水平字形串写入 <paramref name="slot"/>，
    /// 供 <see cref="DrawOp.DrawLiveTextSlot"/> 间接回放（高频文本零重录快路径）。
    /// 支持普通直出 ASCII 与带可变字重 / <c>tabular-nums</c> 的单 run OpenType 整形结果。
    /// </summary>
    public bool TryWriteLiveTextSlot(Point origin, LiveTextSlotData slot, Paint? colorOverride = null)
    {
        if (slot is null) throw new ArgumentNullException(nameof(slot));
        EnsureLayout();
        if (_lines.Count != 1 || _frags.Count != 1) return false;

        ref readonly var l0 = ref _lines[0];
        ref readonly var f0 = ref _frags[0];
        if (f0.Item != 0 || f0.Edge != 0 || (f0.Level & 1) != 0 || l0.JustifyExtra != 0) return false;

        var info0 = _styles[0];
        if (info0.Style.Decoration != TextDecorationLine.None
            || (info0.Style.Shadows is not null && info0.Style.Shadows.Count > 0))
            return false;

        var paint = colorOverride ?? info0.Paint;
        if (!TryExtractSolidColor(paint, out var color) || paint.BlendMode != BlendMode.SrcOver || color.A == 0)
            return false;
        if (!(info0.Size > 0) || _items[0].Face is not { } face || face.Metrics.UnitsPerEm <= 0)
            return false;

        float baseY = l0.Baseline - TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);

        // 路径 1：_directGlyphs 零分配快速提取（含单 run 可变字体字重）
        if (_paintData is null && _directGlyphs is { } dg)
        {
            int uStart = f0.UnitStart;
            int count = f0.UnitEnd - uStart;
            if (count <= 0 || count > 256) return false;
            slot.EnsureCapacity(count);
            float px = 0f;
            float lastX = 0f;
            int outIdx = 0;
            for (int i = 0; i < count; i++)
            {
                ref readonly var u = ref _units[uStart + i];
                if (u.GlyphCount > 0)
                {
                    slot.Glyphs[outIdx] = dg[uStart + i];
                    lastX = px;
                    slot.Xs[outIdx] = px;
                    outIdx++;
                }
                px += u.Advance;
            }
            if (outIdx == 0) return false;
            var synth = _items[0].Synthetic;
            slot.Face = face;
            slot.Variation = _items[0].Variation;
            slot.Size = info0.Size;
            slot.RunFlags = synth;
            slot.Origin = new Point(origin.X + l0.X + f0.X, origin.Y + baseY);
            slot.LocalBounds = GlyphRun.ComputeHorizontalBounds(face, info0.Size, synth, 0f, lastX);
            slot.Paint = new AwAUI.Graphics.Commands.PaintData(color, -1, BlendMode.SrcOver);
            slot.Count = outIdx;
            return true;
        }

        // 路径 2：单 run 整形结果（含 SF Pro 可变字重、tabular-nums 等 OpenType 特性）
        var data = _paintData ??= BuildPaintData(null);
        if (data.ActiveRuns.Length != 1 || data.Under.Length != 0 || data.Through.Length != 0 || data.Shadows.Length != 0)
            return false;
        ref readonly var r = ref data.ActiveRuns[0];
        var run = r.Run;
        int n = run.Glyphs.Length;
        if (n <= 0 || n > 256) return false;
        var pos = run.Positions;
        for (int i = 0; i < n; i++)
            if (pos[i].Y != 0f) return false;

        slot.EnsureCapacity(n);
        var glyphsSpan = run.Glyphs;
        for (int i = 0; i < n; i++)
        {
            slot.Glyphs[i] = glyphsSpan[i];
            slot.Xs[i] = pos[i].X;
        }
        slot.Face = run.Face;
        slot.Variation = run.Variation;
        slot.Size = run.Size;
        slot.RunFlags = run.Flags;
        slot.Origin = new Point(origin.X + r.X, origin.Y + r.Y);
        slot.LocalBounds = run.Bounds;
        slot.Paint = new AwAUI.Graphics.Commands.PaintData(color, -1, BlendMode.SrcOver);
        slot.Count = n;
        return true;
    }

    static bool TryExtractSolidColor(Paint paint, out Color color)
    {
        if (paint.TryGetValue(out color)) return true;
        if (paint.TryGetValue(out Brush brush) && brush is SolidColorBrush scb)
        {
            color = scb.Color;
            return true;
        }
        color = default;
        return false;
    }

    /// <summary>
    /// 高频动态文本（如 <c>BindFormatted</c> 电平表读数、帧号）的原位零分配更新快路径：
    /// 结合每样式缓存的 ASCII 单字与成对字距表（经真实 <see cref="TextShaper"/> 验证，完整支持可变字重与 <c>tabular-nums</c>），
    /// 在单行未换行前提下直接覆写 <paramref name="slot"/>，跳过完整段落重建、布局与 DisplayList 重录。
    /// </summary>
    public bool TryUpdateLiveTextSlotFast(
        ReadOnlySpan<char> text,
        float contentWidth,
        float maxWidth,
        Point origin,
        LiveTextSlotData slot,
        out bool widthChanged,
        Paint? colorOverride = null)
    {
        widthChanged = false;
        if (slot is null || text.IsEmpty || text.Length > 256) return false;
        if (_isShared || _rich is not null || _styles.Length != 1 || _items.Length != 1 || _lines.Count != 1)
            return false;
        if (_singleParaLevel != 0 || _items[0].Placeholder >= 0 || (_items[0].Level & 1) != 0
            || _layoutExtras?.PristineUnits is not null) return false;

        var info0 = _styles[0];
        if (info0.Style.TextTransform != TextTransform.None
            || info0.Style.Decoration != TextDecorationLine.None
            || (info0.Style.Shadows is not null && info0.Style.Shadows.Count > 0)
            || info0.LetterSpacing != 0f
            || info0.WordSpacing != 0f
            || !(info0.Size > 0))
            return false;

        var paint = colorOverride ?? info0.Paint;
        if (!TryExtractSolidColor(paint, out var color) || paint.BlendMode != BlendMode.SrcOver || color.A == 0)
            return false;
        if (_items[0].Face is not { } face || !ReferenceEquals(face, info0.Primary) || face.Metrics.UnitsPerEm <= 0)
            return false;

        var align = _style.TextAlign;
        if (align is not (TextAlign.Left or TextAlign.Start or TextAlign.Center or TextAlign.Right or TextAlign.End))
            return false;

        bool collapsesSpaces = _style.CollapsesSpaces;
        int n = text.Length;
        for (int i = 0; i < n; i++)
        {
            char c = text[i];
            if ((uint)(c - 0x20) >= (0x7F - 0x20)) return false;
            if (collapsesSpaces && c == ' ' && (i == 0 || i == n - 1 || text[i - 1] == ' '))
                return false;
        }

        var synth = _items[0].Synthetic;
        var variation = _items[0].Variation;
        var cache = _liveAsciiCache ??= LiveAsciiShapeCache.GetOrCreate(
            _engine.Shaper, face, info0.Size, info0.Style.Locale, variation, info0.Features);

        slot.EnsureCapacity(n);
        float px = 0f;
        float lastX = 0f;
        char prev = '\0';
        for (int i = 0; i < n; i++)
        {
            char c = text[i];
            if (!cache.TryGetChar(c, out ushort gid, out float adv))
                return false;
            if (i > 0)
            {
                if (!cache.TryGetPairKern(prev, c, out float kern))
                    return false;
                px += kern;
            }
            slot.Glyphs[i] = gid;
            lastX = px;
            slot.Xs[i] = px;
            px += adv;
            prev = c;
        }

        float totalW = px;
        if (totalW > maxWidth)
            return false;

        float alignX = align switch
        {
            TextAlign.Center => MathF.Max(0f, (contentWidth - totalW) * 0.5f),
            TextAlign.Right or TextAlign.End => MathF.Max(0f, contentWidth - totalW),
            _ => 0f,
        };

        ref readonly var l0 = ref _lines[0];
        float baseY = l0.Baseline - TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);

        widthChanged = MathF.Abs(totalW - _width) > 0.01f;
        _width = totalW;

        if (_fastTextChars is null || _fastTextChars.Length < n)
            _fastTextChars = new char[Math.Max(n, 32)];
        text.CopyTo(_fastTextChars);
        _source = null;
        _sourceLength = n;
        _text = _fastTextChars;
        _shapeText = _fastTextChars;
        _pendingLiveText = true;

        slot.Face = face;
        slot.Variation = variation;
        slot.Size = info0.Size;
        slot.RunFlags = synth;
        slot.Origin = new Point(origin.X + alignX, origin.Y + baseY);
        slot.LocalBounds = GlyphRun.ComputeHorizontalBounds(face, info0.Size, synth, 0f, lastX);
        slot.Paint = new AwAUI.Graphics.Commands.PaintData(color, -1, BlendMode.SrcOver);
        slot.Count = n;
        return true;
    }

    // 已经整形的等宽数字串：数字替换不会改变 ASCII 断行类别、空白折叠或分段。
    // 必须验证实际字形、左右字距和最终 advance，不能仅凭 tabular-nums 假定等宽。
    // 先暂存全部改动，失败时旧布局仍可使用；成功后调用方照常失效绘制数据。
    bool TryReplaceDigits(ReadOnlySpan<char> text, LiveAsciiShapeCache cache, float spacing)
    {
        var old = SourceSpan;
        int n = text.Length;
        if (_pendingLiveText || n != old.Length || n != _unitCount || n > 64
            || _directGlyphs is null || _directGlyphsShared || _directGlyphs.Length < n) return false;
        Span<ushort> glyphs = stackalloc ushort[n];
        for (int i = 0; i < n; i++)
        {
            char c = text[i];
            if (c == old[i]) { glyphs[i] = _directGlyphs[i]; continue; }
            if ((uint)(c - '0') > 9 || (uint)(old[i] - '0') > 9 || !cache.TryGetChar(c, out glyphs[i], out float advance)) return false;
            int prev = i - 1, next = i + 1;
            while (prev >= 0 && _units[prev].GlyphCount == 0) prev--;
            while (next < n && _units[next].GlyphCount == 0) next++;
            if (prev >= 0 && text[prev] == old[prev]
                && (!cache.TryGetPairKern(text[prev], old[i], out float before)
                    || !cache.TryGetPairKern(text[prev], c, out float after) || before != after)) return false;
            advance += spacing;
            if (next < n)
            {
                if ((uint)(text[next] - ' ') >= 95 || !cache.TryGetChar(text[next], out _, out _)
                    || !cache.TryGetPairKern(c, text[next], out float kern)) return false;
                advance += kern;
            }
            if (advance != _units[i].Advance) return false;
        }
        glyphs.CopyTo(_directGlyphs);
        return true;
    }

    bool TryShapeNumber(ReadOnlySpan<char> text, LiveAsciiShapeCache cache, float spacing, ushort[] glyphs)
    {
        Span<ushort> ids = stackalloc ushort[32];
        Span<float> advances = stackalloc float[32];
        int n = text.Length;
        float width = 0;
        for (int i = 0; i < n; i++)
        {
            char c = text[i];
            if ((uint)(c - '0') > 9 && !(c is '.' or ',' && i > 0 && i + 1 < n
                && (uint)(text[i - 1] - '0') <= 9 && (uint)(text[i + 1] - '0') <= 9)) return false;
            ref readonly var u = ref _units[i];
            var flags = i + 1 == n ? UnitFlags.BreakAfter | UnitFlags.MandatoryBreakAfter : UnitFlags.None;
            if (u.Piece != 0 || u.Start != i || u.End != i + 1 || u.GlyphStart != i || u.GlyphCount != 1 || u.Flags != flags
                || !cache.TryGetChar(c, out ids[i], out float advance)) return false;
            advances[i] = advance + spacing;
            if (i == 0) continue;
            if (!cache.TryGetPairKern(text[i - 1], c, out float kern)) return false;
            advances[i - 1] += kern;
            width += advances[i - 1];
        }
        ids[..n].CopyTo(glyphs);
        for (int i = 0; i < n; i++) _units[i].Advance = advances[i];
        _segments[0].Width = width + advances[n - 1];
        return true;
    }

    /// <summary>
    /// 支持可变字重（如 SF Pro <c>wght=500/700</c>）、OpenType 特性（如 <c>tabular-nums</c>）及 CSS 空白折叠的可打印 ASCII 原位零分配快更：
    /// 复用经真实 <see cref="TextShaper"/> 验证的 <see cref="LiveAsciiShapeCache"/>，直接原位刷新
    /// <see cref="_directGlyphs"/>、<see cref="_units"/> 与 <see cref="_segments"/>，彻底跳过 <see cref="ParagraphBuilder"/> 与全量 OpenType 整形。
    /// </summary>
    unsafe bool TryPopulateFastShapedAscii(
        ReadOnlySpan<char> text,
        ref Item[]? itemsBuf,
        ref Unit[]? unitsBuf,
        out int unitCountOut,
        ref Segment[]? segmentsBuf,
        out int segCountOut,
        ref ushort[]? directGlyphsBuf,
        bool canReuseDirectGlyphs,
        out bool hasSkippedOut)
    {
        unitCountOut = 0;
        segCountOut = 0;
        hasSkippedOut = false;
        if (_singleParaLevel != 0 || _items.Length != 1 || _styles.Length != 1) return false;
        ref readonly var prevItem = ref _items[0];
        if (prevItem.Placeholder >= 0 || (prevItem.Level & 1) != 0) return false;
        var info0 = _styles[0];
        if (info0.Style.TextTransform != TextTransform.None || !(info0.Size > 0)) return false;
        if (prevItem.Face is not { } face || !ReferenceEquals(face, info0.Primary) || face.Metrics.UnitsPerEm <= 0)
            return false;

        int n = text.Length;
        bool collapsesSpaces = _style.CollapsesSpaces;
        bool hasLatin = false;
        bool needsLineBreak = false;
        bool hasCollapsed = false;
        int segCount = 1;

        var cache = _liveAsciiCache ??= LiveAsciiShapeCache.GetOrCreate(
            _engine.Shaper, face, info0.Size, info0.Style.Locale, prevItem.Variation, info0.Features);

        if (_directGlyphsHasSkipped && TryReplaceDigits(text, cache, info0.LetterSpacing))
        {
            unitCountOut = _unitCount;
            segCountOut = _segmentCount;
            hasSkippedOut = true;
            return true;
        }

        // 连续数值更新：只复用已有的单段、每字符一个字形的缓冲。使用和完整整形相同的
        // 实际字距（包括比例数字和小数点），先验证完整串，再一次写入，失败不污染旧布局。
        if (canReuseDirectGlyphs && n is > 0 and <= 32 && n == _unitCount && _segmentCount == 1
            && prevItem.Start == 0 && prevItem.End == n && !_directGlyphsHasSkipped && prevItem.Script == Script.Common
            && _directGlyphs is { } digits && digits.Length >= n && _segments[0].HangStart == n
            && _segments[0].Mandatory && _segments[0].UnitStart == 0 && _segments[0].UnitEnd == n
            && TryShapeNumber(text, cache, info0.LetterSpacing, digits))
        {
            unitCountOut = n;
            segCountOut = 1;
            return true;
        }

        bool afterSpace = collapsesSpaces;
        char prevKeptChar = '\0';
        bool hasPrevKept = false;

        fixed (char* pt = text)
        {
            for (int i = 0; i < n; i++)
            {
                char c = pt[i];
                if ((uint)(c - 0x20) >= (0x7F - 0x20)) return false;
                if (collapsesSpaces && c == ' ' && afterSpace)
                {
                    hasCollapsed = true;
                    needsLineBreak = true;
                    continue;
                }
                if (!cache.TryGetChar(c, out _, out _)) return false;
                if (hasPrevKept && !cache.TryGetPairKern(prevKeptChar, c, out _)) return false;
                prevKeptChar = c;
                hasPrevKept = true;
                afterSpace = collapsesSpaces && c == ' ';

                if (IsSafeAsciiBreakChar(c))
                {
                    if ((uint)(c - 'A') <= 25u || (uint)(c - 'a') <= 25u) hasLatin = true;
                }
                else if (c is '.' or ',' or ':' or ';')
                {
                    if (i == 0 || pt[i - 1] == ' ') needsLineBreak = true;
                    else if (i + 1 < n)
                    {
                        char next = pt[i + 1];
                        if (next != ' ' && (uint)(next - '0') > 9u) needsLineBreak = true;
                    }
                }
                else if (c == '+' && i == 0 && n > 1 && (uint)(pt[1] - '0') <= 9u)
                {
                }
                else
                {
                    needsLineBreak = true;
                }

                if (!needsLineBreak && i > 0 && pt[i - 1] == ' ' && c != ' ') segCount++;
            }
        }

        if (!hasPrevKept) return false; // 全空格折叠后为空，走完整路径

        byte[]? rentedBreaks = null;
        char[]? rentedCollapsed = null;
        Span<byte> breakFlags = needsLineBreak
            ? (n + 1 <= 256 ? stackalloc byte[n + 1] : (rentedBreaks = System.Buffers.ArrayPool<byte>.Shared.Rent(n + 1)).AsSpan(0, n + 1))
            : default;
        Span<char> collapsedBuf = hasCollapsed
            ? (n <= 256 ? stackalloc char[n] : (rentedCollapsed = System.Buffers.ArrayPool<char>.Shared.Rent(n)).AsSpan(0, n))
            : default;
        try
        {
            if (hasCollapsed)
            {
                bool sp = true;
                for (int i = 0; i < n; i++)
                {
                    char c = text[i];
                    if (c == ' ')
                    {
                        collapsedBuf[i] = sp ? Zwsp : ' ';
                        sp = true;
                    }
                    else
                    {
                        collapsedBuf[i] = c;
                        sp = false;
                    }
                }
            }

            if (needsLineBreak)
            {
                breakFlags.Clear();
                var e = TextSegmenter.EnumerateLineBreaks(hasCollapsed ? collapsedBuf : text, _style.LineBreak);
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

            var updatedItem = prevItem;
            updatedItem.Start = 0;
            updatedItem.End = n;
            updatedItem.Script = hasLatin ? Script.Latin : Script.Common;
            if (itemsBuf is null || itemsBuf.Length != 1)
                itemsBuf = new Item[1];
            itemsBuf[0] = updatedItem;

            ushort[] directGlyphs;
            if (canReuseDirectGlyphs && directGlyphsBuf is not null && directGlyphsBuf.Length >= n)
                directGlyphs = directGlyphsBuf;
            else
                directGlyphs = directGlyphsBuf = new ushort[canReuseDirectGlyphs ? Math.Max(n, Math.Max(32, (directGlyphsBuf?.Length ?? 0) * 2)) : n];

            Unit[] units;
            if (unitsBuf is null)
                units = unitsBuf = new Unit[Math.Max(n, 32)];
            else if (unitsBuf.Length < n)
                units = unitsBuf = new Unit[Math.Max(n, Math.Max(16, unitsBuf.Length * 2))];
            else
                units = unitsBuf;

            Segment[] segments;
            if (segmentsBuf is null)
                segments = segmentsBuf = new Segment[Math.Max(segCount, 4)];
            else if (segmentsBuf.Length < segCount)
                segments = segmentsBuf = new Segment[Math.Max(segCount, segmentsBuf.Length * 2)];
            else
                segments = segmentsBuf;

            float letterSpacing = info0.LetterSpacing;
            float wordSpacing = info0.WordSpacing;
            UnitFlags spaceFlags = _style.WhiteSpace != WhiteSpace.Pre ? (UnitFlags.Space | UnitFlags.Hang) : UnitFlags.Space;

            int segStart = 0, segIdx = 0;
            float segWidth = 0f;

            fixed (char* pt = text)
            {
                for (int i = 0; i < n; i++)
                {
                    bool isLast = i + 1 == n;
                    bool breakAfter = isLast || (needsLineBreak ? breakFlags[i + 1] != 0 : (pt[i] == ' ' && pt[i + 1] != ' '));
                    bool removed = hasCollapsed && collapsedBuf[i] == Zwsp;
                    float adv;
                    UnitFlags uf;
                    if (removed)
                    {
                        directGlyphs[i] = 0;
                        adv = 0f;
                        uf = UnitFlags.None;
                        if (breakAfter)
                            uf |= isLast ? (UnitFlags.BreakAfter | UnitFlags.MandatoryBreakAfter) : UnitFlags.BreakAfter;
                        units[i] = new Unit
                        {
                            Start = i,
                            End = i + 1,
                            Piece = 0,
                            GlyphStart = i,
                            Advance = 0f,
                            GlyphCount = 0,
                            Flags = uf,
                        };
                    }
                    else
                    {
                        char c = pt[i];
                        cache.TryGetChar(c, out ushort gid, out float baseAdv);
                        directGlyphs[i] = gid;

                        adv = baseAdv + letterSpacing;
                        if (c == ' ') adv += wordSpacing;
                        if (!isLast)
                        {
                            int nextIdx = i + 1;
                            if (hasCollapsed)
                                while (nextIdx < n && collapsedBuf[nextIdx] == Zwsp) nextIdx++;
                            if (nextIdx < n && cache.TryGetPairKern(c, pt[nextIdx], out float kern))
                                adv += kern;
                        }

                        uf = c == ' ' ? spaceFlags : UnitFlags.None;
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
                    }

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

            unitCountOut = n;
            segCountOut = segIdx;
            hasSkippedOut = hasCollapsed;
            return true;
        }
        finally
        {
            if (rentedBreaks is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rentedBreaks);
            if (rentedCollapsed is not null)
                System.Buffers.ArrayPool<char>.Shared.Return(rentedCollapsed);
        }
    }

    /// <summary>
    /// 按（整形器、字型、字号、语言、可变轴、OpenType 特性）共享的 95 字符可打印 ASCII 整形结果与成对字距验证缓存。
    /// 首次遇到字符或相邻字符对时调用真实 <see cref="TextShaper"/> 验证无连字/无上下文替换/无垂直偏移后再缓存，
    /// 保证与完整 OpenType 整形结果逐字形、逐像素完全一致。
    /// </summary>
    sealed class LiveAsciiShapeCache
    {
        const int First = 0x20;
        const int Count = 95;
        const byte StateUnknown = 0;
        const byte StateSafe = 1;
        const byte StateUnsafe = 2;

        static readonly object s_cacheLock = new();
        static readonly List<(CacheKey Key, LiveAsciiShapeCache Cache)> s_caches = new();
        const int MaxCaches = 64;

        readonly TextShaper _shaper;
        readonly FontFace _face;
        readonly float _size;
        readonly string? _language;
        readonly FontVariation _variation;
        readonly FontFeature[]? _features;

        readonly byte[] _charState = new byte[Count];
        readonly ushort[] _charGlyph = new ushort[Count];
        readonly float[] _charAdv = new float[Count];

        // 惰性按首字符分配的成对字距与安全行（只有真正出现过的字符才会分配 95 槽）
        readonly byte[]?[] _pairState = new byte[]?[Count];
        readonly float[]?[] _pairKern = new float[]?[Count];

        readonly object _fillLock = new();

        readonly struct CacheKey : IEquatable<CacheKey>
        {
            public readonly TextShaper Shaper;
            public readonly FontFace Face;
            public readonly float Size;
            public readonly string? Language;
            public readonly FontVariation Variation;
            public readonly FontFeature[]? Features;

            public CacheKey(TextShaper shaper, FontFace face, float size, string? language, FontVariation variation, FontFeature[]? features)
            {
                Shaper = shaper;
                Face = face;
                Size = size;
                Language = language;
                Variation = variation;
                Features = features;
            }

            public bool Equals(CacheKey other) =>
                ReferenceEquals(Shaper, other.Shaper)
                && ReferenceEquals(Face, other.Face)
                && BitConverter.SingleToInt32Bits(Size) == BitConverter.SingleToInt32Bits(other.Size)
                && string.Equals(Language, other.Language, StringComparison.Ordinal)
                && Variation.Equals(other.Variation)
                && FeaturesEqual(Features, other.Features);

            static bool FeaturesEqual(FontFeature[]? a, FontFeature[]? b)
            {
                if (ReferenceEquals(a, b)) return true;
                if (a is null || b is null || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (a[i].Tag != b[i].Tag || a[i].Value != b[i].Value) return false;
                return true;
            }
        }

        LiveAsciiShapeCache(TextShaper shaper, FontFace face, float size, string? language, FontVariation variation, FontFeature[]? features)
        {
            _shaper = shaper;
            _face = face;
            _size = size;
            _language = language;
            _variation = variation;
            _features = features;
        }

        public static LiveAsciiShapeCache GetOrCreate(
            TextShaper shaper, FontFace face, float size, string? language, FontVariation variation, FontFeature[]? features)
        {
            var key = new CacheKey(shaper, face, size, language, variation, features);
            lock (s_cacheLock)
            {
                for (int i = s_caches.Count - 1; i >= 0; i--)
                {
                    if (s_caches[i].Key.Equals(key))
                        return s_caches[i].Cache;
                }
                if (s_caches.Count >= MaxCaches)
                    s_caches.RemoveAt(0);
                var created = new LiveAsciiShapeCache(shaper, face, size, language, variation, features);
                s_caches.Add((key, created));
                return created;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetChar(char c, out ushort glyph, out float advance)
        {
            int idx = c - First;
            byte st = Volatile.Read(ref _charState[idx]);
            if (st == StateSafe)
            {
                glyph = _charGlyph[idx];
                advance = _charAdv[idx];
                return true;
            }
            if (st == StateUnsafe)
            {
                glyph = 0;
                advance = 0f;
                return false;
            }
            return FillChar(c, idx, out glyph, out advance);
        }

        bool FillChar(char c, int idx, out ushort glyph, out float advance)
        {
            lock (_fillLock)
            {
                byte st = _charState[idx];
                if (st == StateSafe) { glyph = _charGlyph[idx]; advance = _charAdv[idx]; return true; }
                if (st == StateUnsafe) { glyph = 0; advance = 0f; return false; }

                Span<char> one = stackalloc char[1];
                one[0] = c;
                var script = IsAsciiLetter(c) ? Script.Latin : Script.Common;
                var run = _shaper.Shape(new ShapeRequest(one, _face, _size)
                {
                    RightToLeft = false,
                    Script = script,
                    Language = _language,
                    Variation = _variation,
                    Features = _features,
                });
                if (run.Glyphs.Length == 1 && run.Offsets[0].X == 0f && run.Offsets[0].Y == 0f && run.Advances[0].Y == 0f)
                {
                    glyph = run.Glyphs[0];
                    advance = run.Advances[0].X;
                    _charGlyph[idx] = glyph;
                    _charAdv[idx] = advance;
                    Volatile.Write(ref _charState[idx], StateSafe);
                    return true;
                }
                Volatile.Write(ref _charState[idx], StateUnsafe);
                glyph = 0;
                advance = 0f;
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetPairKern(char prev, char cur, out float kern)
        {
            int i1 = prev - First;
            int i2 = cur - First;
            var rowSt = Volatile.Read(ref _pairState[i1]);
            if (rowSt is not null)
            {
                byte st = Volatile.Read(ref rowSt[i2]);
                if (st == StateSafe)
                {
                    kern = _pairKern[i1]![i2];
                    return true;
                }
                if (st == StateUnsafe)
                {
                    kern = 0f;
                    return false;
                }
            }
            return FillPair(prev, cur, i1, i2, out kern);
        }

        bool FillPair(char prev, char cur, int i1, int i2, out float kern)
        {
            lock (_fillLock)
            {
                var rowSt = _pairState[i1];
                var rowK = _pairKern[i1];
                if (rowSt is null)
                {
                    rowSt = new byte[Count];
                    rowK = new float[Count];
                    _pairKern[i1] = rowK;
                    Volatile.Write(ref _pairState[i1], rowSt);
                }
                byte st = rowSt[i2];
                if (st == StateSafe) { kern = rowK![i2]; return true; }
                if (st == StateUnsafe) { kern = 0f; return false; }

                ushort g1 = _charGlyph[i1];
                ushort g2 = _charGlyph[i2];
                float adv1 = _charAdv[i1];
                float adv2 = _charAdv[i2];

                Span<char> pair = stackalloc char[2];
                pair[0] = prev;
                pair[1] = cur;
                var script = (IsAsciiLetter(prev) || IsAsciiLetter(cur)) ? Script.Latin : Script.Common;
                var run = _shaper.Shape(new ShapeRequest(pair, _face, _size)
                {
                    RightToLeft = false,
                    Script = script,
                    Language = _language,
                    Variation = _variation,
                    Features = _features,
                });
                if (run.Glyphs.Length == 2
                    && run.Glyphs[0] == g1 && run.Glyphs[1] == g2
                    && run.Offsets[0].X == 0f && run.Offsets[0].Y == 0f
                    && run.Offsets[1].X == 0f && run.Offsets[1].Y == 0f
                    && run.Advances[0].Y == 0f && run.Advances[1].Y == 0f
                    && MathF.Abs(run.Advances[1].X - adv2) <= 1e-4f)
                {
                    kern = run.Advances[0].X - adv1;
                    rowK![i2] = kern;
                    Volatile.Write(ref rowSt[i2], StateSafe);
                    return true;
                }
                Volatile.Write(ref rowSt[i2], StateUnsafe);
                kern = 0f;
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsAsciiLetter(char c) => (uint)(c - 'A') <= 25u || (uint)(c - 'a') <= 25u;
    }
}
