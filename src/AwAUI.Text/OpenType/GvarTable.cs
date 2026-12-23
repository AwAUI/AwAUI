using System;
using System.Numerics;

namespace AwAUI.Text.OpenType;

/// <summary>'gvar' 表：TrueType 字形轮廓点与复合组件偏移的可变字体增量与 IUP 插值。</summary>
internal sealed class GvarTable
{
    const ushort SharedPointNumbersFlag = 0x8000;
    const ushort TupleCountMask = 0x0FFF;
    const ushort EmbeddedPeakTuple = 0x8000;
    const ushort IntermediateRegion = 0x4000;
    const ushort PrivatePointNumbers = 0x2000;
    const ushort TupleIndexMask = 0x0FFF;

    const byte DeltasAreZero = 0x80;
    const byte DeltasAreWords = 0x40;
    const byte DeltaRunCountMask = 0x3F;

    readonly ReadOnlyMemory<byte> _data;
    readonly int _axisCount;
    readonly int _sharedTupleCount;
    readonly int _sharedTuplesOffset;
    readonly int _glyphCount;
    readonly bool _longOffsets;
    readonly int _glyphVarDataArrayOffset;
    readonly int _offsetsPos;

    GvarTable(ReadOnlyMemory<byte> data, int axisCount, int sharedTupleCount, int sharedTuplesOffset,
        int glyphCount, bool longOffsets, int glyphVarDataArrayOffset, int offsetsPos)
    {
        _data = data;
        _axisCount = axisCount;
        _sharedTupleCount = sharedTupleCount;
        _sharedTuplesOffset = sharedTuplesOffset;
        _glyphCount = glyphCount;
        _longOffsets = longOffsets;
        _glyphVarDataArrayOffset = glyphVarDataArrayOffset;
        _offsetsPos = offsetsPos;
    }

    public int AxisCount => _axisCount;

    public static GvarTable Parse(ReadOnlyMemory<byte> data, int expectedAxisCount)
    {
        var s = data.Span;
        if (s.Length < 20) throw new InvalidFontException("'gvar' table is too short.");
        int major = Be.U16(s, 0);
        if (major != 1) throw new InvalidFontException($"Unsupported 'gvar' major version {major}.");
        int axisCount = Be.U16(s, 4);
        if (axisCount != expectedAxisCount) throw new InvalidFontException("'gvar' axisCount does not match 'fvar'.");
        int sharedTupleCount = Be.U16(s, 6);
        int sharedTuplesOffset = Be.Offset32(s, 8);
        int glyphCount = Be.U16(s, 12);
        ushort flags = Be.U16(s, 14);
        bool longOffsets = (flags & 1) != 0;
        int glyphVarDataArrayOffset = Be.Offset32(s, 16);

        int offsetsPos = 20;
        long offsetsSize = (long)(glyphCount + 1) * (longOffsets ? 4 : 2);
        if (offsetsPos + offsetsSize > s.Length) throw new InvalidFontException("'gvar' offsets array is truncated.");
        if ((long)sharedTuplesOffset + (long)sharedTupleCount * axisCount * 2 > s.Length)
            throw new InvalidFontException("'gvar' shared tuples are out of range.");

        return new GvarTable(data, axisCount, sharedTupleCount, sharedTuplesOffset, glyphCount, longOffsets, glyphVarDataArrayOffset, offsetsPos);
    }

    /// <summary>
    /// 计算简单字形或复合组件（<paramref name="pointCount"/> 个点 + 4 个幻影点）的增量。
    /// <paramref name="deltasOut"/> 长于 <paramref name="pointCount"/> 时同时输出幻影点的增量（左、右、上、下）。
    /// </summary>
    public void AccumulateDeltas(int glyph, ReadOnlySpan<float> coords, int pointCount,
        ReadOnlySpan<Vector2> origPoints, ReadOnlySpan<int> contourEnds, Span<Vector2> deltasOut)
    {
        deltasOut.Clear();
        if ((uint)glyph >= (uint)_glyphCount || coords.Length < _axisCount) return;

        var s = _data.Span;
        long start = GetGlyphOffset(s, glyph);
        long end = GetGlyphOffset(s, glyph + 1);
        if (end <= start) return;

        long basePos = (long)_glyphVarDataArrayOffset + start;
        long limit = (long)_glyphVarDataArrayOffset + end;
        if (basePos < 0 || limit > s.Length || basePos + 4 > limit) return;

        int gPos = (int)basePos;
        int gLimit = (int)limit;
        ushort tupleVariationCount = Be.U16(s, gPos);
        int dataOffset = Be.U16(s, gPos + 2);
        int tupleCount = tupleVariationCount & TupleCountMask;
        bool hasSharedPoints = (tupleVariationCount & SharedPointNumbersFlag) != 0;

        int headerPos = gPos + 4;
        int serPos = gPos + dataOffset;
        if (serPos > gLimit) return;

        int totalPoints = pointCount + 4; // 含 4 个幻影点
        int[]? sharedPoints = null;
        int sharedPointCount = -1; // -1 表示尚未读取；0 表示全部点
        if (hasSharedPoints)
        {
            sharedPointCount = ReadPackedPoints(s, ref serPos, gLimit, totalPoints, out sharedPoints);
        }

        // 复用临时缓冲
        var tupleDx = new float[totalPoints];
        var tupleDy = new float[totalPoints];
        var referenced = !contourEnds.IsEmpty ? new bool[pointCount] : null;

        for (int t = 0; t < tupleCount; t++)
        {
            if (headerPos + 4 > gLimit) break;
            int varDataSize = Be.U16(s, headerPos);
            ushort tupleIndex = Be.U16(s, headerPos + 2);
            headerPos += 4;

            int peakOffset;
            if ((tupleIndex & EmbeddedPeakTuple) != 0)
            {
                peakOffset = headerPos;
                headerPos += _axisCount * 2;
            }
            else
            {
                int sharedIdx = tupleIndex & TupleIndexMask;
                if (sharedIdx >= _sharedTupleCount) return;
                peakOffset = _sharedTuplesOffset + sharedIdx * _axisCount * 2;
            }

            int startOffset = 0, endOffset = 0;
            bool hasIntermediate = (tupleIndex & IntermediateRegion) != 0;
            if (hasIntermediate)
            {
                startOffset = headerPos;
                endOffset = headerPos + _axisCount * 2;
                headerPos += _axisCount * 4;
            }

            if (headerPos > gLimit || serPos + varDataSize > gLimit) return;
            int tupleDataStart = serPos;
            int tupleDataEnd = serPos + varDataSize;
            serPos = tupleDataEnd;

            float scalar = ComputeScalar(s, coords, peakOffset, hasIntermediate, startOffset, endOffset);
            if (scalar == 0f) continue;

            int p = tupleDataStart;
            int ptCount;
            int[]? ptIndices;
            if ((tupleIndex & PrivatePointNumbers) != 0)
            {
                ptCount = ReadPackedPoints(s, ref p, tupleDataEnd, totalPoints, out ptIndices);
            }
            else
            {
                ptCount = sharedPointCount;
                ptIndices = sharedPoints;
            }

            int deltaCount = ptCount == 0 ? totalPoints : ptCount;
            var dx = new int[deltaCount];
            var dy = new int[deltaCount];
            ReadPackedDeltas(s, ref p, tupleDataEnd, dx);
            ReadPackedDeltas(s, ref p, tupleDataEnd, dy);

            if (ptCount == 0)
            {
                int copyLen = Math.Min(totalPoints, deltasOut.Length);
                for (int i = 0; i < copyLen; i++)
                    deltasOut[i] += new Vector2(dx[i] * scalar, dy[i] * scalar);
            }
            else if (ptIndices is not null)
            {
                Array.Clear(tupleDx, 0, totalPoints);
                Array.Clear(tupleDy, 0, totalPoints);
                if (referenced is not null) Array.Clear(referenced, 0, pointCount);

                for (int i = 0; i < ptCount; i++)
                {
                    int idx = ptIndices[i];
                    if ((uint)idx < (uint)totalPoints)
                    {
                        tupleDx[idx] = dx[i];
                        tupleDy[idx] = dy[i];
                        if (referenced is not null && idx < pointCount) referenced[idx] = true;
                    }
                }

                if (referenced is not null && !origPoints.IsEmpty)
                {
                    InterpolateUnreferencedPoints(origPoints, contourEnds, referenced, tupleDx, tupleDy);
                }

                int copyLen = Math.Min(totalPoints, deltasOut.Length);
                for (int i = 0; i < copyLen; i++)
                    deltasOut[i] += new Vector2(tupleDx[i] * scalar, tupleDy[i] * scalar);
            }
        }
    }

    long GetGlyphOffset(ReadOnlySpan<byte> s, int index)
    {
        int p = _offsetsPos + index * (_longOffsets ? 4 : 2);
        return _longOffsets ? Be.U32(s, p) : Be.U16(s, p) * 2L;
    }

    float ComputeScalar(ReadOnlySpan<byte> s, ReadOnlySpan<float> coords, int peakOffset, bool hasIntermediate, int startOffset, int endOffset)
    {
        float scalar = 1f;
        for (int a = 0; a < _axisCount; a++)
        {
            float peak = Be.F2Dot14(s, peakOffset + a * 2);
            if (peak == 0f) continue;

            float coord = coords[a];
            float factor;
            if (hasIntermediate)
            {
                float start = Be.F2Dot14(s, startOffset + a * 2);
                float end = Be.F2Dot14(s, endOffset + a * 2);
                if (coord < start || coord > end) return 0f;
                if (coord == peak) factor = 1f;
                else if (coord < peak)
                {
                    float d = peak - start;
                    factor = d != 0f ? (coord - start) / d : 0f;
                }
                else
                {
                    float d = end - peak;
                    factor = d != 0f ? (end - coord) / d : 0f;
                }
            }
            else
            {
                if (coord == 0f) return 0f;
                if (peak < 0f)
                {
                    if (coord < peak || coord > 0f) return 0f;
                    factor = coord / peak;
                }
                else
                {
                    if (coord > peak || coord < 0f) return 0f;
                    factor = coord / peak;
                }
            }

            if (factor <= 0f) return 0f;
            scalar *= factor;
        }
        return scalar;
    }

    /// <summary>读取压缩点号。返回 0 表示“全部点”，否则返回点数并输出索引数组。</summary>
    static int ReadPackedPoints(ReadOnlySpan<byte> s, ref int pos, int limit, int maxPoints, out int[]? indices)
    {
        indices = null;
        if (pos >= limit) return 0;
        int count = s[pos++];
        if (count == 0) return 0;
        if ((count & 0x80) != 0)
        {
            if (pos >= limit) return 0;
            count = ((count & 0x7F) << 8) | s[pos++];
        }
        if (count <= 0) return 0;

        indices = new int[count];
        int filled = 0;
        int pt = 0;
        while (filled < count && pos < limit)
        {
            byte runHeader = s[pos++];
            bool words = (runHeader & 0x80) != 0;
            int runLen = (runHeader & 0x7F) + 1;
            for (int i = 0; i < runLen && filled < count; i++)
            {
                if (words)
                {
                    if (pos + 2 > limit) { filled = count; break; }
                    pt += (s[pos] << 8) | s[pos + 1];
                    pos += 2;
                }
                else
                {
                    if (pos >= limit) { filled = count; break; }
                    pt += s[pos++];
                }
                indices[filled++] = pt < maxPoints ? pt : -1;
            }
        }
        return filled;
    }

    static void ReadPackedDeltas(ReadOnlySpan<byte> s, ref int pos, int limit, int[] deltas)
    {
        int filled = 0;
        int count = deltas.Length;
        while (filled < count && pos < limit)
        {
            byte ctrl = s[pos++];
            int runLen = (ctrl & DeltaRunCountMask) + 1;
            if ((ctrl & DeltasAreZero) != 0)
            {
                int end = Math.Min(count, filled + runLen);
                for (; filled < end; filled++) deltas[filled] = 0;
            }
            else if ((ctrl & DeltasAreWords) != 0)
            {
                for (int i = 0; i < runLen && filled < count; i++)
                {
                    if (pos + 2 > limit) return;
                    deltas[filled++] = (short)((s[pos] << 8) | s[pos + 1]);
                    pos += 2;
                }
            }
            else
            {
                for (int i = 0; i < runLen && filled < count; i++)
                {
                    if (pos >= limit) return;
                    deltas[filled++] = (sbyte)s[pos++];
                }
            }
        }
    }

    /// <summary>OpenType IUP（未引用点插值）：按轮廓独立在 X 和 Y 方向插值。</summary>
    static void InterpolateUnreferencedPoints(ReadOnlySpan<Vector2> orig, ReadOnlySpan<int> contourEnds,
        bool[] referenced, float[] dx, float[] dy)
    {
        int start = 0;
        for (int c = 0; c < contourEnds.Length; c++)
        {
            int end = contourEnds[c];
            if (end < start || end >= orig.Length) { start = end + 1; continue; }

            int firstRef = -1;
            for (int i = start; i <= end; i++)
            {
                if (referenced[i]) { firstRef = i; break; }
            }
            if (firstRef < 0) { start = end + 1; continue; }

            int len = end - start + 1;
            int prevRef = firstRef;
            // 从 firstRef 后绕一圈找下一个引用点，对中间的未引用点插值
            int cur = firstRef;
            for (int step = 1; step <= len; step++)
            {
                int idx = start + (firstRef - start + step) % len;
                if (referenced[idx])
                {
                    if (idx != prevRef)
                    {
                        InterpolateSpan(orig, start, len, prevRef, idx, dx, dy);
                    }
                    else
                    {
                        // 整个轮廓只有一个引用点：所有点平移相同的量
                        float ox = dx[prevRef], oy = dy[prevRef];
                        for (int k = start; k <= end; k++)
                        {
                            if (!referenced[k]) { dx[k] = ox; dy[k] = oy; }
                        }
                    }
                    prevRef = idx;
                }
                cur = idx;
            }

            start = end + 1;
        }
    }

    static void InterpolateSpan(ReadOnlySpan<Vector2> orig, int contourStart, int contourLen,
        int p1, int p2, float[] dx, float[] dy)
    {
        float x1 = orig[p1].X, x2 = orig[p2].X, dx1 = dx[p1], dx2 = dx[p2];
        float y1 = orig[p1].Y, y2 = orig[p2].Y, dy1 = dy[p1], dy2 = dy[p2];

        int pos = p1;
        while (true)
        {
            pos = contourStart + (pos - contourStart + 1) % contourLen;
            if (pos == p2) break;

            float px = orig[pos].X;
            dx[pos] = IupAxis(px, x1, x2, dx1, dx2);
            float py = orig[pos].Y;
            dy[pos] = IupAxis(py, y1, y2, dy1, dy2);
        }
    }

    static float IupAxis(float p, float c1, float c2, float d1, float d2)
    {
        if (c1 == c2) return d1 == d2 ? d1 : 0f;
        if (c1 < c2)
        {
            if (p <= c1) return d1;
            if (p >= c2) return d2;
        }
        else
        {
            if (p >= c1) return d1;
            if (p <= c2) return d2;
        }
        return d1 + (p - c1) / (c2 - c1) * (d2 - d1);
    }
}
