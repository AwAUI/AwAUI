using System;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

public sealed partial class DrawingContext
{
    /// <summary>
    /// 绘制索引三角形网格（操作码 40，#324）：支持顶点色插值、可选位图纹理 UV 映射、全局 <paramref name="tint"/> 染色、
    /// <paramref name="opacity"/> 与全部 <see cref="BlendMode"/> 混合模式。
    /// <para>
    /// 当 <paramref name="mesh"/> 需要跨帧复用时优先调用本重载以实现录制期零堆分配；若仅提供纹理但 <see cref="VertexMesh.TexCoords"/>
    /// 为空，则忽略纹理仅按顶点色与 <paramref name="tint"/> 渲染。
    /// </para>
    /// </summary>
    public void DrawVertices(
        VertexMesh mesh,
        Bitmap? texture = null,
        BlendMode blendMode = BlendMode.SrcOver,
        ImageSampling sampling = ImageSampling.Linear,
        Color? tint = null,
        float opacity = 1f,
        bool antiAlias = true)
    {
        if (mesh is null) throw new ArgumentNullException(nameof(mesh));
        if (mesh.IsEmpty || !mesh.Bounds.IsFinite) return;
        if (float.IsNaN(opacity) || float.IsInfinity(opacity)) return;
        if (opacity <= 0f && blendMode == BlendMode.SrcOver) return;
        if (opacity < 0f) opacity = 0f;
        if (opacity > 1f) opacity = 1f;

        Color effectiveTint = tint ?? Color.White;
        if (effectiveTint.IsTransparent && blendMode == BlendMode.SrcOver) return;

        bool useTexture = texture is not null && !mesh.TexCoords.IsEmpty && texture.Width > 0 && texture.Height > 0;
        int meshRef = AddResource(mesh);
        int imageRef = useTexture ? AddResource(texture!) : -1;

        Include(mesh.Bounds);
        Write(DrawOp.DrawVertices, antiAlias ? DrawFlags.AntiAlias : DrawFlags.None,
            new DrawVerticesCmd(meshRef, imageRef, effectiveTint, opacity, blendMode, sampling));
    }

    /// <summary>
    /// 便捷即时重载：从局部顶点坐标、可选归一化纹理坐标（<c>[0, 1]</c>）、可选非预乘顶点色与可选 16 位索引构造
    /// <see cref="VertexMesh"/> 并录制 <see cref="DrawOp.DrawVertices"/>。
    /// </summary>
    public void DrawVertices(
        VertexMode mode,
        ReadOnlySpan<Point> positions,
        ReadOnlySpan<Point> texCoords = default,
        ReadOnlySpan<Color> colors = default,
        ReadOnlySpan<ushort> indices = default,
        Bitmap? texture = null,
        BlendMode blendMode = BlendMode.SrcOver,
        ImageSampling sampling = ImageSampling.Linear,
        Color? tint = null,
        float opacity = 1f,
        bool antiAlias = true)
    {
        if (positions.Length < 3) return;
        var mesh = new VertexMesh(mode, positions, texCoords, colors, indices);
        DrawVertices(mesh, texture, blendMode, sampling, tint, opacity, antiAlias);
    }
}
