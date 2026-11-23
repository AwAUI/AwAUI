using System;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.WebGL;
using Xunit;

namespace AwAUI.Browser.Tests;

/// <summary>
/// WebGL2 RHI 的纯逻辑：操作码契约、命令编码顺序、BGRA/R8 上传打包、预乘清屏色与着色器源。
/// 解释器（awaui-webgl.js）由 node/webgl-smoke.mjs 用记录式假 WebGL2 上下文验证。
/// </summary>
public sealed class WebGLEncoderTests
{
    [Fact]
    public void OpcodeValuesAreStable()
    {
        // 与 awaui-webgl.js 顶部的 OP_* 常量一一对应
        Assert.Equal(1, WebGLOpcode.CreateTexture);
        Assert.Equal(2, WebGLOpcode.DestroyTexture);
        Assert.Equal(3, WebGLOpcode.UploadTexture);
        Assert.Equal(4, WebGLOpcode.CopyTexture);
        Assert.Equal(5, WebGLOpcode.BeginPass);
        Assert.Equal(6, WebGLOpcode.EndPass);
        Assert.Equal(7, WebGLOpcode.SetPipeline);
        Assert.Equal(8, WebGLOpcode.SetScissor);
        Assert.Equal(9, WebGLOpcode.SetTexture);
        Assert.Equal(10, WebGLOpcode.SetBuffer);
        Assert.Equal(11, WebGLOpcode.SetUniforms);
        Assert.Equal(12, WebGLOpcode.Draw);
        Assert.Equal(13, WebGLOpcode.ReadPixels);
        Assert.Equal(14, WebGLOpcode.Present);
    }

    [Fact]
    public void EncodesAFullFrameInOrder()
    {
        var e = new WebGLEncoder();
        e.CreateTexture(7, 64, 32, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget);
        e.UploadTexture(7, new PixelRect(1, 2, 2, 1), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 8, GpuTextureFormat.Rgba8Unorm);
        e.BeginPass(0, 320, 200, GpuLoadAction.Clear, new Color(1f, 0.5f, 0f, 0.5f));
        e.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver);
        e.SetScissor(new PixelRect(3, 4, 5, 6));
        e.SetTexture(GpuQuadUniforms.CoverageTextureSlot, 7, GpuSamplerFilter.Nearest);
        e.SetBuffer(0, 9, 0, 176, 0, 176);
        e.SetBuffer(2, 10, 0, 128, 0, 128);
        int uniforms = e.AppendData(new byte[32], 4);
        e.SetUniforms(1, uniforms, 32);
        e.Draw(4, 2, 1);
        e.EndPass();
        int pixels = 4;
        e.ReadPixels(0, new PixelRect(0, 0, 2, 2), (IntPtr)pixels);
        e.Present();

        var r = new WebGLCommandReader(e.Commands);

        Assert.Equal(WebGLOpcode.CreateTexture, r.ReadOpcode());
        Assert.Equal(7, r.ReadInt32());
        Assert.Equal(64, r.ReadInt32());
        Assert.Equal(32, r.ReadInt32());
        Assert.Equal(0, r.ReadByte());       // RGBA8
        Assert.Equal(3, r.ReadByte());       // Sampled | RenderTarget
        Assert.Equal(1, r.ReadByte());       // has framebuffer

        Assert.Equal(WebGLOpcode.UploadTexture, r.ReadOpcode());
        Assert.Equal(7, r.ReadInt32());
        Assert.Equal(1, r.ReadInt32());
        Assert.Equal(2, r.ReadInt32());
        Assert.Equal(2, r.ReadInt32());
        Assert.Equal(1, r.ReadInt32());
        int uploadOffset = r.ReadInt32();
        int uploadLength = r.ReadInt32();
        Assert.Equal(8, uploadLength);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, e.Data.Slice(uploadOffset, uploadLength).ToArray());

        Assert.Equal(WebGLOpcode.BeginPass, r.ReadOpcode());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(320, r.ReadInt32());
        Assert.Equal(200, r.ReadInt32());
        Assert.Equal(1, r.ReadByte());       // Clear
        Assert.Equal(0.5f, r.ReadFloat());   // premultiplied R
        Assert.Equal(0.25f, r.ReadFloat());  // premultiplied G
        Assert.Equal(0f, r.ReadFloat());
        Assert.Equal(0.5f, r.ReadFloat());

        Assert.Equal(WebGLOpcode.SetPipeline, r.ReadOpcode());
        Assert.Equal((byte)GpuPipelineKind.Quad, r.ReadByte());
        Assert.Equal((byte)GpuBlendState.PremultipliedOver, r.ReadByte());

        Assert.Equal(WebGLOpcode.SetScissor, r.ReadOpcode());
        Assert.Equal(3, r.ReadInt32());
        Assert.Equal(4, r.ReadInt32());
        Assert.Equal(5, r.ReadInt32());
        Assert.Equal(6, r.ReadInt32());

        Assert.Equal(WebGLOpcode.SetTexture, r.ReadOpcode());
        Assert.Equal(0, r.ReadByte());
        Assert.Equal(7, r.ReadInt32());
        Assert.Equal(0, r.ReadByte());

        Assert.Equal(WebGLOpcode.SetBuffer, r.ReadOpcode());
        Assert.Equal(0, r.ReadByte());
        Assert.Equal(9, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(176, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(176, r.ReadInt32());

        Assert.Equal(WebGLOpcode.SetBuffer, r.ReadOpcode());
        Assert.Equal(2, r.ReadByte());
        Assert.Equal(10, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(128, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(128, r.ReadInt32());

        Assert.Equal(WebGLOpcode.SetUniforms, r.ReadOpcode());
        Assert.Equal(1, r.ReadByte());
        Assert.Equal(uniforms, r.ReadInt32());
        Assert.Equal(32, r.ReadInt32());

        Assert.Equal(WebGLOpcode.Draw, r.ReadOpcode());
        Assert.Equal(4, r.ReadInt32());
        Assert.Equal(2, r.ReadInt32());
        Assert.Equal(1, r.ReadInt32());

        Assert.Equal(WebGLOpcode.EndPass, r.ReadOpcode());

        Assert.Equal(WebGLOpcode.ReadPixels, r.ReadOpcode());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(0, r.ReadInt32());
        Assert.Equal(2, r.ReadInt32());
        Assert.Equal(2, r.ReadInt32());
        Assert.Equal(pixels, r.ReadInt32());

        Assert.Equal(WebGLOpcode.Present, r.ReadOpcode());
        Assert.True(r.End);
    }

    [Fact]
    public void BgraUploadsAreSwappedToRgba()
    {
        var e = new WebGLEncoder();
        // 两个像素：B,G,R,A / 9,8,7,6
        var source = new byte[] { 30, 20, 10, 255, 9, 8, 7, 6 };
        e.UploadTexture(1, new PixelRect(0, 0, 2, 1), source, 8, GpuTextureFormat.Bgra8Unorm);
        var r = new WebGLCommandReader(e.Commands);
        Assert.Equal(WebGLOpcode.UploadTexture, r.ReadOpcode());
        r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
        int offset = r.ReadInt32();
        int length = r.ReadInt32();
        Assert.Equal(8, length);
        Assert.Equal(new byte[] { 10, 20, 30, 255, 7, 8, 9, 6 }, e.Data.Slice(offset, length).ToArray());
    }

    [Fact]
    public void R8UploadsAreTightlyPacked()
    {
        var e = new WebGLEncoder();
        // 3×2，行距 5（多出的字节被丢弃）
        var source = new byte[]
        {
            1, 2, 3, 99, 99,
            4, 5, 6, 99, 99,
        };
        e.UploadTexture(2, new PixelRect(0, 0, 3, 2), source, 5, GpuTextureFormat.R8Unorm);
        var r = new WebGLCommandReader(e.Commands);
        Assert.Equal(WebGLOpcode.UploadTexture, r.ReadOpcode());
        r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
        int offset = r.ReadInt32();
        int length = r.ReadInt32();
        Assert.Equal(6, length);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, e.Data.Slice(offset, length).ToArray());
    }

    [Fact]
    public void ClearColorIsClampedAndPremultiplied()
    {
        var e = new WebGLEncoder();
        e.BeginPass(3, 10, 10, GpuLoadAction.Clear, new Color(2f, -1f, 0.5f, 0.5f));
        var r = new WebGLCommandReader(e.Commands);
        Assert.Equal(WebGLOpcode.BeginPass, r.ReadOpcode());
        Assert.Equal(3, r.ReadInt32());
        r.ReadInt32(); r.ReadInt32();
        Assert.Equal(1, r.ReadByte());
        Assert.Equal(0.5f, r.ReadFloat());   // clamp(2) * 0.5
        Assert.Equal(0f, r.ReadFloat());     // clamp(-1) * 0.5
        Assert.Equal(0.25f, r.ReadFloat());
        Assert.Equal(0.5f, r.ReadFloat());
    }

    [Fact]
    public void DataAppendsAreAligned()
    {
        var e = new WebGLEncoder();
        int a = e.AppendData(new byte[] { 1, 2, 3 }, 4);
        int b = e.AppendData(new byte[] { 4, 5 }, 4);
        int c = e.AppendData(new byte[] { 6, 7 }, 256);
        Assert.Equal(0, a);
        Assert.Equal(4, b);
        Assert.Equal(256, c);
        Assert.Equal(258, e.DataLength);
        Assert.Equal(0, e.Data[3]);
    }

    [Fact]
    public void ShaderSourcesAreGlslEs300()
    {
        Assert.StartsWith("#version 300 es", WebGLShaderSources.VertexSource);
        Assert.StartsWith("#version 300 es", WebGLShaderSources.FragmentSource);
        Assert.Contains("texelFetch", WebGLShaderSources.FragmentSource);
        Assert.Contains("gl_VertexID", WebGLShaderSources.VertexSource);
        // 默认帧缓冲与纹理的 y 方向差异由一个 uniform 区分
        Assert.Contains("uniform float u_flipY;", WebGLShaderSources.VertexSource);
        Assert.Contains("uniform float u_flipY;", WebGLShaderSources.FragmentSource);
        // Metal 专有语法不应出现在 GLSL 源里
        Assert.DoesNotContain("[[stage_in]]", WebGLShaderSources.FragmentSource);
        Assert.DoesNotContain("texture2d<", WebGLShaderSources.FragmentSource);
        Assert.DoesNotContain("#include <metal_stdlib>", WebGLShaderSources.FragmentSource);
        // GLSL ES 3.00 的内建函数表里没有 fmod（ANGLE 会报 no matching overload）；回绕用 mod。
        Assert.DoesNotContain("fmod(", WebGLShaderSources.FragmentSource);
        Assert.Contains("mod(t, 2.0)", WebGLShaderSources.FragmentSource);
        // 每个 flat varying 在顶点与片元两侧同名
        Assert.Contains("flat out vec4 v_shape;", WebGLShaderSources.VertexSource);
        Assert.Contains("flat in vec4 v_shape;", WebGLShaderSources.FragmentSource);
        Assert.Contains("flat out uvec4 v_kinds;", WebGLShaderSources.VertexSource);
        Assert.Contains("flat in uvec4 v_kinds;", WebGLShaderSources.FragmentSource);
    }

    [Fact]
    public void InstanceLayoutMatchesAttributeStride()
    {
        // 解释器按 176 字节步长绑定 11 个实例属性；这是 RHI 着色器契约的一部分
        Assert.Equal(176, GpuQuadInstance.SizeInBytes);
        Assert.Equal(11 * 16, GpuQuadInstance.SizeInBytes);
        Assert.Equal(4, GpuQuadUniforms.VertexCount);
        Assert.Equal(64, GpuClipShape.SizeInBytes);
    }
}
