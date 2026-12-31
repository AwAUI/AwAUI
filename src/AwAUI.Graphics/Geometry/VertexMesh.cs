using System;

namespace AwAUI.Graphics;

/// <summary>
/// <see cref="VertexMesh"/> 与 <see cref="DrawingContext.DrawVertices(VertexMesh, Bitmap?, BlendMode, ImageSampling, Color?, float, bool)"/>
/// 的三角形图元装配模式。
/// </summary>
public enum VertexMode : byte
{
    /// <summary>每 3 个顶点（或索引）构成一个独立三角形：(0,1,2), (3,4,5), …。</summary>
    Triangles = 0,
    /// <summary>三角形带：相邻三角形共享前两个顶点，(0,1,2), (1,2,3), (2,3,4), …。</summary>
    TriangleStrip = 1,
    /// <summary>三角形扇：以首顶点为公共顶点，(0,1,2), (0,2,3), (0,3,4), …。</summary>
    TriangleFan = 2,
}

/// <summary>
/// 不可变的索引三角形网格资源（类似 <see cref="VectorPath"/> / <see cref="Text.GlyphRun"/>），可跨帧复用并由
/// <see cref="DrawingContext.DrawVertices(VertexMesh, Bitmap?, BlendMode, ImageSampling, Color?, float, bool)"/> 直接引用。
/// <para>
/// <see cref="Positions"/> 为局部坐标；<see cref="TexCoords"/> 为可选归一化纹理坐标（<c>[0, 1] × [0, 1]</c>，
/// 原点在位图左上角）；<see cref="Colors"/> 为可选非预乘顶点色；<see cref="Indices"/> 为可选 16 位索引。
/// </para>
/// </summary>
public sealed class VertexMesh
{
    readonly Point[] _positions;
    readonly Point[] _texCoords;
    readonly Color[] _colors;
    readonly ushort[] _indices;

    /// <summary>构造不可变三角形网格，拷贝输入切片并预先校验索引与计算包围盒。</summary>
    public VertexMesh(
        VertexMode mode,
        ReadOnlySpan<Point> positions,
        ReadOnlySpan<Point> texCoords = default,
        ReadOnlySpan<Color> colors = default,
        ReadOnlySpan<ushort> indices = default)
    {
        if (mode is not (VertexMode.Triangles or VertexMode.TriangleStrip or VertexMode.TriangleFan))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown VertexMode.");
        if (!texCoords.IsEmpty && texCoords.Length != positions.Length)
            throw new ArgumentException("TexCoords length must be empty or match Positions length.", nameof(texCoords));
        if (!colors.IsEmpty && colors.Length != positions.Length)
            throw new ArgumentException("Colors length must be empty or match Positions length.", nameof(colors));
        if (positions.Length > ushort.MaxValue + 1 && !indices.IsEmpty)
            throw new ArgumentException("Indexed meshes support at most 65536 vertices.", nameof(positions));

        for (int i = 0; i < indices.Length; i++)
        {
            if (indices[i] >= positions.Length)
                throw new ArgumentOutOfRangeException(nameof(indices), $"Index {indices[i]} at position {i} exceeds vertex count {positions.Length}.");
        }

        Mode = mode;
        _positions = positions.IsEmpty ? Array.Empty<Point>() : positions.ToArray();
        _texCoords = texCoords.IsEmpty ? Array.Empty<Point>() : texCoords.ToArray();
        _colors = colors.IsEmpty ? Array.Empty<Color>() : colors.ToArray();
        _indices = indices.IsEmpty ? Array.Empty<ushort>() : indices.ToArray();

        int effectiveCount = _indices.Length > 0 ? _indices.Length : _positions.Length;
        TriangleCount = mode switch
        {
            VertexMode.Triangles => effectiveCount / 3,
            VertexMode.TriangleStrip or VertexMode.TriangleFan => effectiveCount >= 3 ? effectiveCount - 2 : 0,
            _ => 0,
        };

        Bounds = ComputeBounds(_positions, _indices, TriangleCount, mode);
    }

    /// <summary>图元装配模式。</summary>
    public VertexMode Mode { get; }

    /// <summary>顶点局部坐标。</summary>
    public ReadOnlySpan<Point> Positions => _positions;

    /// <summary>可选归一化纹理坐标（<c>[0, 1] × [0, 1]</c>）；未提供时为空。</summary>
    public ReadOnlySpan<Point> TexCoords => _texCoords;

    /// <summary>可选非预乘顶点色；未提供时为空。</summary>
    public ReadOnlySpan<Color> Colors => _colors;

    /// <summary>可选 16 位顶点索引；为空时按顺序 <c>0..VertexCount-1</c> 装配。</summary>
    public ReadOnlySpan<ushort> Indices => _indices;

    /// <summary>顶点数。</summary>
    public int VertexCount => _positions.Length;

    /// <summary>装配出的三角形总数。</summary>
    public int TriangleCount { get; }

    /// <summary>所有参与三角形装配的有限顶点的局部包围盒；无有效三角形时为空矩形。</summary>
    public Rect Bounds { get; }

    /// <summary>是否不包含任何三角形。</summary>
    public bool IsEmpty => TriangleCount == 0;

    /// <summary>取出第 <paramref name="triangleIndex"/> 个三角形的三个顶点索引。</summary>
    public bool TryGetTriangle(int triangleIndex, out int i0, out int i1, out int i2)
    {
        if ((uint)triangleIndex >= (uint)TriangleCount)
        {
            i0 = i1 = i2 = 0;
            return false;
        }

        int s0, s1, s2;
        switch (Mode)
        {
            case VertexMode.Triangles:
                int b = triangleIndex * 3;
                s0 = b; s1 = b + 1; s2 = b + 2;
                break;
            case VertexMode.TriangleStrip:
                // 保持奇偶条带一致绕向（(i, i+1, i+2) 与 (i+1, i, i+2)）
                if ((triangleIndex & 1) == 0) { s0 = triangleIndex; s1 = triangleIndex + 1; s2 = triangleIndex + 2; }
                else { s0 = triangleIndex + 1; s1 = triangleIndex; s2 = triangleIndex + 2; }
                break;
            case VertexMode.TriangleFan:
                s0 = 0; s1 = triangleIndex + 1; s2 = triangleIndex + 2;
                break;
            default:
                i0 = i1 = i2 = 0;
                return false;
        }

        if (_indices.Length > 0)
        {
            i0 = _indices[s0];
            i1 = _indices[s1];
            i2 = _indices[s2];
        }
        else
        {
            i0 = s0;
            i1 = s1;
            i2 = s2;
        }
        return (uint)i0 < (uint)_positions.Length && (uint)i1 < (uint)_positions.Length && (uint)i2 < (uint)_positions.Length;
    }

    static Rect ComputeBounds(Point[] positions, ushort[] indices, int triangleCount, VertexMode mode)
    {
        if (triangleCount == 0) return default;
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool any = false;

        int usedCount = mode == VertexMode.Triangles ? triangleCount * 3 : triangleCount + 2;
        for (int i = 0; i < usedCount; i++)
        {
            int vi = indices.Length > 0 ? indices[i] : i;
            Point p = positions[vi];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) continue;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            any = true;
        }
        return any ? Rect.FromLTRB(minX, minY, maxX, maxY) : default;
    }
}
