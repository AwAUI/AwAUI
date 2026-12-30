using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// <see cref="GlesCommandList"/> 热路径优化单元测试（无需真实 EGL 驱动）：
/// 验证 VAO 一次性初始化、实例属性指针缓存、GL 状态镜像缓存与失效、以及跨帧 VBO Orphaning。
/// </summary>
public class GlesCommandListTests
{
    sealed class FakeGl
    {
        int _nextVao = 100;
        int _nextBuf = 200;
        int _nextTex = 300;

        public int GenVertexArraysCalls { get; private set; }
        public int BindVertexArrayCalls { get; private set; }
        public int DeleteVertexArraysCalls { get; private set; }
        public List<uint> EnabledAttribs { get; } = new();
        public List<(uint Index, uint Divisor)> Divisors { get; } = new();
        public List<(uint Index, int Offset)> AttribPointers { get; } = new();
        public List<(uint Index, int Offset)> AttribIPointers { get; } = new();

        public int GenBuffersCalls { get; private set; }
        public int DeleteBuffersCalls { get; private set; }
        public List<(uint Target, int Size, IntPtr Data, uint Usage)> BufferDataCalls { get; } = new();
        public List<(uint Target, int Offset, int Size)> BufferSubDataCalls { get; } = new();

        public List<int> UseProgramCalls { get; } = new();
        public List<uint> EnableCalls { get; } = new();
        public List<uint> DisableCalls { get; } = new();
        public int BlendEquationCalls { get; private set; }
        public int BlendFuncSeparateCalls { get; private set; }

        public List<uint> ActiveTextureCalls { get; } = new();
        public List<(uint Target, int Texture)> BindTextureCalls { get; } = new();
        public List<(uint Unit, int Sampler)> BindSamplerCalls { get; } = new();
        public List<uint> ClearCalls { get; } = new();
        public List<(int SrcX0, int SrcY0, int SrcX1, int SrcY1, int DstX0, int DstY0, int DstX1, int DstY1)> BlitCalls { get; } = new();
        public List<(int X, int Y, int Width, int Height)> ReadPixelsCalls { get; } = new();
        public int DrawCalls { get; private set; }

        public GlesApi CreateApi()
        {
            var overrides = new Dictionary<string, Delegate>(StringComparer.Ordinal)
            {
                ["glGetString"] = new GlGetStringDelegate(_ => IntPtr.Zero),
                ["glGetError"] = new GlGetErrorDelegate(() => GL_NO_ERROR),
                ["glGetIntegerv"] = new GlGetIntegervDelegate((uint _, out int v) => v = 0),
                ["glGenTextures"] = new GlGenTexturesDelegate((int _, out int t) => t = ++_nextTex),
                ["glDeleteTextures"] = new GlDeleteTexturesDelegate((int _, ref int _) => { }),
                ["glBindTexture"] = new GlBindTextureDelegate((target, tex) => BindTextureCalls.Add((target, tex))),
                ["glTexImage2D"] = new GlTexImage2DDelegate((_, _, _, _, _, _, _, _, _) => { }),
                ["glTexSubImage2D"] = new GlTexSubImage2DDelegate((_, _, _, _, _, _, _, _, _) => { }),
                ["glTexParameteri"] = new GlTexParameteriDelegate((_, _, _) => { }),
                ["glActiveTexture"] = new GlActiveTextureDelegate(u => ActiveTextureCalls.Add(u)),
                ["glGenSamplers"] = new GlGenSamplersDelegate((int _, out int s) => s = 1),
                ["glDeleteSamplers"] = new GlDeleteSamplersDelegate((int _, ref int _) => { }),
                ["glBindSampler"] = new GlBindSamplerDelegate((u, s) => BindSamplerCalls.Add((u, s))),
                ["glSamplerParameteri"] = new GlSamplerParameteriDelegate((_, _, _) => { }),
                ["glGenVertexArrays"] = new GlGenVertexArraysDelegate((int _, out int v) => { GenVertexArraysCalls++; v = ++_nextVao; }),
                ["glBindVertexArray"] = new GlBindVertexArrayDelegate(_ => BindVertexArrayCalls++),
                ["glDeleteVertexArrays"] = new GlDeleteVertexArraysDelegate((int _, ref int _) => DeleteVertexArraysCalls++),
                ["glEnableVertexAttribArray"] = new GlEnableVertexAttribArrayDelegate(idx => EnabledAttribs.Add(idx)),
                ["glVertexAttribPointer"] = new GlVertexAttribPointerDelegate((idx, _, _, _, _, ptr) => AttribPointers.Add((idx, ptr.ToInt32()))),
                ["glVertexAttribIPointer"] = new GlVertexAttribIPointerDelegate((idx, _, _, _, ptr) => AttribIPointers.Add((idx, ptr.ToInt32()))),
                ["glVertexAttribDivisor"] = new GlVertexAttribDivisorDelegate((idx, div) => Divisors.Add((idx, div))),
                ["glGenBuffers"] = new GlGenBuffersDelegate((int _, out int b) => { GenBuffersCalls++; b = ++_nextBuf; }),
                ["glDeleteBuffers"] = new GlDeleteBuffersDelegate((int _, ref int _) => DeleteBuffersCalls++),
                ["glBindBuffer"] = new GlBindBufferDelegate((_, _) => { }),
                ["glBufferData"] = new GlBufferDataDelegate((t, sz, data, usage) => BufferDataCalls.Add((t, sz.ToInt32(), data, usage))),
                ["glBufferSubData"] = new GlBufferSubDataDelegate((t, off, sz, _) => BufferSubDataCalls.Add((t, off.ToInt32(), sz.ToInt32()))),
                ["glBindBufferBase"] = new GlBindBufferBaseDelegate((_, _, _) => { }),
                ["glCreateShader"] = new GlCreateShaderDelegate(_ => 1),
                ["glShaderSource"] = new GlShaderSourceDelegate((_, _, _, _) => { }),
                ["glCompileShader"] = new GlCompileShaderDelegate(_ => { }),
                ["glGetShaderiv"] = new GlGetShaderivDelegate((int _, uint _, out int v) => v = 1),
                ["glGetShaderInfoLog"] = new GlGetShaderInfoLogDelegate((int _, int _, out int l, IntPtr _) => l = 0),
                ["glDeleteShader"] = new GlDeleteShaderDelegate(_ => { }),
                ["glCreateProgram"] = new GlCreateProgramDelegate(() => 1),
                ["glAttachShader"] = new GlAttachShaderDelegate((_, _) => { }),
                ["glLinkProgram"] = new GlLinkProgramDelegate(_ => { }),
                ["glGetProgramiv"] = new GlGetProgramivDelegate((int _, uint _, out int v) => v = 1),
                ["glGetProgramInfoLog"] = new GlGetProgramInfoLogDelegate((int _, int _, out int l, IntPtr _) => l = 0),
                ["glDeleteProgram"] = new GlDeleteProgramDelegate(_ => { }),
                ["glUseProgram"] = new GlUseProgramDelegate(p => UseProgramCalls.Add(p)),
                ["glGetUniformLocation"] = new GlGetUniformLocationDelegate((_, _) => 0),
                ["glGetUniformBlockIndex"] = new GlGetUniformBlockIndexDelegate((_, _) => 0u),
                ["glUniformBlockBinding"] = new GlUniformBlockBindingDelegate((_, _, _) => { }),
                ["glUniform1i"] = new GlUniform1iDelegate((_, _) => { }),
                ["glDrawArraysInstanced"] = new GlDrawArraysInstancedDelegate((_, _, _, _) => DrawCalls++),
                ["glEnable"] = new GlEnableDelegate(c => EnableCalls.Add(c)),
                ["glDisable"] = new GlDisableDelegate(c => DisableCalls.Add(c)),
                ["glBlendFuncSeparate"] = new GlBlendFuncSeparateDelegate((_, _, _, _) => BlendFuncSeparateCalls++),
                ["glBlendEquation"] = new GlBlendEquationDelegate(_ => BlendEquationCalls++),
                ["glViewport"] = new GlViewportDelegate((_, _, _, _) => { }),
                ["glScissor"] = new GlScissorDelegate((_, _, _, _) => { }),
                ["glClearColor"] = new GlClearColorDelegate((_, _, _, _) => { }),
                ["glClear"] = new GlClearDelegate(mask => ClearCalls.Add(mask)),
                ["glColorMask"] = new GlColorMaskDelegate((_, _, _, _) => { }),
                ["glPixelStorei"] = new GlPixelStoreiDelegate((_, _) => { }),
                ["glReadPixels"] = new GlReadPixelsDelegate((x, y, w, h, _, _, _) => ReadPixelsCalls.Add((x, y, w, h))),
                ["glBlitFramebuffer"] = new GlBlitFramebufferDelegate((sx0, sy0, sx1, sy1, dx0, dy0, dx1, dy1, _, _) =>
                    BlitCalls.Add((sx0, sy0, sx1, sy1, dx0, dy0, dx1, dy1))),
                ["glGenFramebuffers"] = new GlGenFramebuffersDelegate((int _, out int f) => f = 1),
                ["glDeleteFramebuffers"] = new GlDeleteFramebuffersDelegate((int _, ref int _) => { }),
                ["glBindFramebuffer"] = new GlBindFramebufferDelegate((_, _) => { }),
                ["glFramebufferTexture2D"] = new GlFramebufferTexture2DDelegate((_, _, _, _, _) => { }),
                ["glCheckFramebufferStatus"] = new GlCheckFramebufferStatusDelegate(_ => GL_FRAMEBUFFER_COMPLETE),
                ["glCopyTexSubImage2D"] = new GlCopyTexSubImage2DDelegate((_, _, _, _, _, _, _, _) => { }),
                ["glFenceSync"] = new GlFenceSyncDelegate((_, _) => (IntPtr)1),
                ["glClientWaitSync"] = new GlClientWaitSyncDelegate((_, _, _) => GL_ALREADY_SIGNALED),
                ["glDeleteSync"] = new GlDeleteSyncDelegate(_ => { }),
                ["glFinish"] = new GlFinishDelegate(() => { }),
                ["glFlush"] = new GlFlushDelegate(() => { }),
            };
            return GlesApi.CreateForTests((name, _) => overrides.TryGetValue(name, out var d) ? d : null);
        }
    }

    static GlesCommandList CreateList(FakeGl gl, bool ownedByDevice = true) =>
        new GlesCommandList(gl.CreateApi(), program: 7, uniformBuffer: 8, samplerNearest: 9, samplerLinear: 10, clipPlaceholderTexture: 11, ownedByDevice);

    [Fact]
    public void Vao_attributes_and_divisors_are_configured_once_and_pointers_are_cached()
    {
        var gl = new FakeGl();
        using var cmd = CreateList(gl, ownedByDevice: true);
        var instances = new GpuQuadInstance[3];
        var range = cmd.Upload(MemoryMarshal.AsBytes(instances.AsSpan()));
        cmd.OnInstanceBuffer(range);

        // 连续两次相同 firstInstance 绘制：VAO 只配置一次，指针也只绑定一次
        cmd.Draw(4, 1, firstInstance: 0);
        cmd.Draw(4, 1, firstInstance: 0);

        Assert.Equal(1, gl.GenVertexArraysCalls);
        Assert.Equal(1, gl.BindVertexArrayCalls);
        Assert.Equal(11, gl.EnabledAttribs.Count);
        Assert.Equal(11, gl.Divisors.Count);
        for (uint i = 0; i < 11; i++)
        {
            Assert.Equal(i, gl.EnabledAttribs[(int)i]);
            Assert.Equal((i, 1u), gl.Divisors[(int)i]);
        }
        Assert.Equal(10, gl.AttribPointers.Count);
        Assert.Single(gl.AttribIPointers);
        Assert.Equal(2, gl.DrawCalls);

        // 改变 firstInstance：只重设属性指针，绝不重复 EnableVertexAttribArray / VertexAttribDivisor
        cmd.Draw(4, 1, firstInstance: 2);
        Assert.Equal(11, gl.EnabledAttribs.Count);
        Assert.Equal(11, gl.Divisors.Count);
        Assert.Equal(20, gl.AttribPointers.Count);
        Assert.Equal(2, gl.AttribIPointers.Count);
        Assert.Equal(2 * GlesShaders.InstanceStride + 160, gl.AttribIPointers[1].Offset);

        cmd.ReleaseGlObjects();
        Assert.Equal(1, gl.DeleteVertexArraysCalls);
        Assert.Equal(1, gl.DeleteBuffersCalls);
    }

    [Fact]
    public void State_mirror_cache_eliminates_redundant_program_blend_clip_and_active_texture_calls()
    {
        var gl = new FakeGl();
        using var cmd = CreateList(gl, ownedByDevice: true);
        var instances = new GpuQuadInstance[2];
        var range = cmd.Upload(MemoryMarshal.AsBytes(instances.AsSpan()));
        cmd.OnInstanceBuffer(range);

        // 同一通道内重复 UsePipeline(PremultipliedOver)：只调一次 UseProgram 与混合状态
        cmd.UsePipeline(GpuBlendState.PremultipliedOver);
        cmd.UsePipeline(GpuBlendState.PremultipliedOver);
        cmd.UsePipeline(GpuBlendState.PremultipliedOver);
        Assert.Single(gl.UseProgramCalls);
        Assert.Single(gl.EnableCalls);
        Assert.Empty(gl.DisableCalls);
        Assert.Equal(1, gl.BlendEquationCalls);
        Assert.Equal(1, gl.BlendFuncSeparateCalls);

        // 切换混合状态：不重复 UseProgram，只切换 GL_BLEND
        cmd.UsePipeline(GpuBlendState.Replace);
        cmd.UsePipeline(GpuBlendState.Replace);
        Assert.Single(gl.UseProgramCalls);
        Assert.Single(gl.DisableCalls);

        // 连续多次绘制：裁剪占位纹理只在首次绑定
        cmd.Draw(4, 1, 0);
        cmd.Draw(4, 1, 0);
        cmd.Draw(4, 1, 0);
        Assert.Single(gl.ActiveTextureCalls);
        Assert.Equal(GL_TEXTURE0 + 4u, gl.ActiveTextureCalls[0]);
        Assert.Single(gl.BindTextureCalls);
        Assert.Equal((GL_TEXTURE_2D, 11), gl.BindTextureCalls[0]);
        Assert.Single(gl.BindSamplerCalls);

        // 重复 SetActiveTexture 相同单元被跳过
        cmd.SetActiveTexture(GL_TEXTURE0 + 4u);
        Assert.Single(gl.ActiveTextureCalls);

        // PassEnded 失效全部状态缓存：下一通道重新生效
        cmd.PassEnded(null!);
        cmd.UsePipeline(GpuBlendState.Replace);
        cmd.BindClipShapeTexture();
        Assert.Equal(2, gl.UseProgramCalls.Count);
        Assert.Equal(2, gl.DisableCalls.Count);
        Assert.Equal(2, gl.BindTextureCalls.Count);

        cmd.ReleaseGlObjects();
    }

    [Fact]
    public void SyncStaging_orphans_vbo_on_first_upload_of_new_frame_and_skips_within_same_frame()
    {
        var gl = new FakeGl();
        using var cmd = CreateList(gl, ownedByDevice: true);

        // 第 1 帧：首次上传分配缓冲（4096 字节），第二次上传直接 BufferSubData，不再调用 BufferData
        var r1 = cmd.Upload(new byte[256]);
        cmd.OnInstanceBuffer(r1);
        Assert.Equal(1, gl.GenBuffersCalls);
        Assert.Single(gl.BufferDataCalls);
        Assert.Equal((GL_ARRAY_BUFFER, 4096, IntPtr.Zero, GL_STREAM_DRAW), gl.BufferDataCalls[0]);
        Assert.Single(gl.BufferSubDataCalls);
        Assert.Equal((GL_ARRAY_BUFFER, 0, 256), gl.BufferSubDataCalls[0]);

        var r2 = cmd.Upload(new byte[256]);
        cmd.OnInstanceBuffer(r2);
        Assert.Equal(1, gl.GenBuffersCalls);
        Assert.Single(gl.BufferDataCalls); // 帧内二次上传绝不 orphan
        Assert.Equal(2, gl.BufferSubDataCalls.Count);
        Assert.Equal((GL_ARRAY_BUFFER, 256, 256), gl.BufferSubDataCalls[1]);

        // Submit 后保留池化 VBO/VAO，BeginFrame 开启第 2 帧
        cmd.Submit().Wait();
        Assert.Equal(0, gl.DeleteBuffersCalls);

        cmd.BeginFrame();
        var r3 = cmd.Upload(new byte[512]);
        cmd.OnInstanceBuffer(r3);

        // 第 2 帧首次上传：复用同一个 VBO 句柄，调用 BufferData(4096, IntPtr.Zero, GL_STREAM_DRAW) 进行 VBO Orphaning！
        Assert.Equal(1, gl.GenBuffersCalls);
        Assert.Equal(2, gl.BufferDataCalls.Count);
        Assert.Equal((GL_ARRAY_BUFFER, 4096, IntPtr.Zero, GL_STREAM_DRAW), gl.BufferDataCalls[1]);
        Assert.Equal(3, gl.BufferSubDataCalls.Count);
        Assert.Equal((GL_ARRAY_BUFFER, 0, 512), gl.BufferSubDataCalls[2]);

        // 第 2 帧第二次上传（仍在容量内）：不再 BufferData
        var r4 = cmd.Upload(new byte[256]);
        cmd.OnInstanceBuffer(r4);
        Assert.Equal(2, gl.BufferDataCalls.Count);
        Assert.Equal(4, gl.BufferSubDataCalls.Count);
        Assert.Equal((GL_ARRAY_BUFFER, 512, 256), gl.BufferSubDataCalls[3]);

        // BeginFrame 也会失效属性指针缓存，确保新帧重新绑定指针（而 VAO divisor 仍不重复设置）
        cmd.Draw(4, 1, 0);
        Assert.Equal(1, gl.GenVertexArraysCalls);
        Assert.Equal(11, gl.EnabledAttribs.Count);
        Assert.Equal(11, gl.Divisors.Count);
        Assert.Equal(10, gl.AttribPointers.Count);

        cmd.ReleaseGlObjects();
    }

    [Fact]
    public void Upload_clip_shapes_uses_texture_unit_4_and_invalidates_clip_binding_cache()
    {
        var gl = new FakeGl();
        using var cmd = CreateList(gl, ownedByDevice: true);
        var inst = new GpuQuadInstance[1];
        var clip = new GpuClipShape[2];
        var instRange = cmd.Upload(MemoryMarshal.AsBytes(inst.AsSpan()));
        var clipRange = cmd.Upload(MemoryMarshal.AsBytes(clip.AsSpan()));

        cmd.OnInstanceBuffer(instRange);
        cmd.Draw(4, 1, 0);
        // 初始绑定占位纹理 11
        Assert.Equal((GL_TEXTURE_2D, 11), gl.BindTextureCalls[gl.BindTextureCalls.Count - 1]);

        // 上传裁剪形状后，纹理单元切换到 unit 4，并使缓存失效；下次 Draw 绑定新裁剪纹理
        cmd.OnClipBuffer(clipRange);
        cmd.Draw(4, 1, 0);
        var lastBind = gl.BindTextureCalls[gl.BindTextureCalls.Count - 1];
        Assert.Equal(GL_TEXTURE_2D, lastBind.Target);
        Assert.True(lastBind.Texture > 300);

        // 再画一次不再重复绑定
        int bindCountBefore = gl.BindTextureCalls.Count;
        cmd.Draw(4, 1, 0);
        Assert.Equal(bindCountBefore, gl.BindTextureCalls.Count);

        cmd.ReleaseGlObjects();
    }

    [Fact]
    public void PerspectiveQuad_uses_dedicated_program_and_128_byte_stride_vao()
    {
        var gl = new FakeGl();
        using var cmd = new GlesCommandList(
            gl.CreateApi(),
            program: 10,
            uniformBuffer: 20,
            samplerNearest: 30,
            samplerLinear: 31,
            clipPlaceholderTexture: 40,
            ownedByDevice: false,
            perspectiveProgram: 11);

        var quadRange = cmd.Upload(new byte[GpuQuadInstance.SizeInBytes], alignment: 16);
        var perspRange = cmd.Upload(new byte[GpuPerspectiveQuadInstance.SizeInBytes * 2], alignment: 16);

        cmd.UsePipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver);
        cmd.OnInstanceBuffer(quadRange);
        cmd.Draw(4, 1, 0);

        cmd.UsePipeline(GpuPipelineKind.PerspectiveQuad, GpuBlendState.PremultipliedOver);
        cmd.OnInstanceBuffer(perspRange);
        cmd.Draw(4, 1, 1);

        Assert.Equal(new[] { 10, 11 }, gl.UseProgramCalls);
        Assert.Equal(2, gl.GenVertexArraysCalls); // 1 for Quad (11 attribs) + 1 for PerspectiveQuad (8 attribs)
        Assert.Equal(11 + 8, gl.EnabledAttribs.Count);
        Assert.Equal(10 + 8, gl.AttribPointers.Count);
        Assert.Single(gl.AttribIPointers); // Only Quad uses uint4 aKinds at location 10
        int expectedBase = perspRange.Offset + GpuPerspectiveQuadInstance.SizeInBytes;
        Assert.Equal((0u, expectedBase), gl.AttribPointers[10]);
        Assert.Equal((7u, expectedBase + 112), gl.AttribPointers[17]);
        Assert.Equal(2, gl.DrawCalls);

        cmd.ReleaseGlObjects();
    }

    [Fact]
    public void Issue318_present_blit_records_diagnostics_and_targets_effective_region_instead_of_square_query()
    {
        var gl = new FakeGl();
        using var cmd = CreateList(gl, ownedByDevice: true);
        var windowSize = new PixelSize(2560, 1440);
        var squareEgl = new PixelSize(2560, 2560);
        var ohosRegion = new SurfacePresentationRegion(new PixelRect(0, 0, 2560, 1440), SurfaceOrigin.BottomLeft, clampToSurface: true);

        // 修复路径：2560x1440 窗口 + 2560x2560 EGL 查询 + BottomLeft 有效区域
        var fixedInfo = cmd.BlitFramebufferToDefaultFramebuffer(
            readFramebuffer: 42,
            textureSize: windowSize,
            surfaceSize: squareEgl,
            hostRegion: ohosRegion,
            capture: true,
            out var captured);
        captured?.Dispose();

        Assert.Single(gl.ClearCalls);
        Assert.Single(gl.BlitCalls);
        Assert.Equal((0, 0, 2560, 1440, 0, 1440, 2560, 0), gl.BlitCalls[0]);
        Assert.Single(gl.ReadPixelsCalls);
        Assert.Equal((0, 0, 2560, 1440), gl.ReadPixelsCalls[0]);
        Assert.False(fixedInfo.UsedDirectFramebuffer);
        Assert.Equal(windowSize, fixedInfo.SwapchainSize);
        Assert.Equal(squareEgl, fixedInfo.QueriedEglSurfaceSize);
        Assert.Equal(new PixelRect(0, 0, 2560, 1440), fixedInfo.PresentationRect);
        Assert.Equal((0, 1440, 2560, 0), (fixedInfo.BlitDestinationX0, fixedInfo.BlitDestinationY0, fixedInfo.BlitDestinationX1, fixedInfo.BlitDestinationY1));

        // 对照：未声明有效区域时保持原有 1:1 顶端对齐语义（Issue #5）
        var legacyInfo = cmd.BlitFramebufferToDefaultFramebuffer(
            readFramebuffer: 42,
            textureSize: windowSize,
            surfaceSize: squareEgl,
            hostRegion: null,
            capture: false,
            out _);
        Assert.Equal(2, gl.ClearCalls.Count);
        Assert.Equal(2, gl.BlitCalls.Count);
        Assert.Equal((0, 0, 2560, 1440, 0, 2560, 2560, 1120), gl.BlitCalls[1]);
        Assert.Equal(new PixelRect(0, 0, 2560, 2560), legacyInfo.PresentationRect);

        // 真正方形窗口 2560x2560：无需清屏，整幅 2560x2560 翻转 blit
        var squareRegion = new SurfacePresentationRegion(new PixelRect(0, 0, 2560, 2560), SurfaceOrigin.BottomLeft, clampToSurface: true);
        var squareInfo = cmd.BlitFramebufferToDefaultFramebuffer(
            readFramebuffer: 42,
            textureSize: squareEgl,
            surfaceSize: squareEgl,
            hostRegion: squareRegion,
            capture: false,
            out _);
        Assert.Equal(2, gl.ClearCalls.Count); // 尺寸与区域完全匹配，不额外清屏
        Assert.Equal((0, 0, 2560, 2560, 0, 2560, 2560, 0), gl.BlitCalls[2]);
        Assert.Equal(new PixelRect(0, 0, 2560, 2560), squareInfo.PresentationRect);

        cmd.ReleaseGlObjects();
    }

    [Fact]
    public void Issue318_pixel_simulation_matches_device_evidence_for_2560x1440_and_2560x2560()
    {
        const int width = 2560;
        const int height = 1440;
        const int markX = 24;
        const int markW = 256;
        const int markH = 144;
        const int markTop = height - 24 - markH; // 1272

        // 按 #318 复现步骤构造 2560x1440 源图（左上角原点）：非黑底、顶部 6 行红、底部 10 行绿、(24,1272) 处 256x144 方向标记
        static uint SourcePixel(int x, int y)
        {
            if (y < 6) return 0xFF0000FFu;                                               // 顶部红条 (R=255)
            if (y >= height - 10) return 0xFF00FF00u;                                    // 底部绿条 (G=255)
            if (x >= markX && x < markX + markW && y >= markTop && y < markTop + markH)
                return 0xFFB2B200u;                                                      // 方向标记青色块
            return 0xFF800000u;                                                          // 非黑底色 (B=128)
        }

        // 在实际可见高度为 [0, height) 的默认帧缓冲上模拟 clear + glBlitFramebuffer，返回左上角行序的窗口快照。
        static uint[] SimulateBlit(GlBlitRect src, GlBlitRect dst)
        {
            var window = new uint[width * height]; // 初始全黑 (0)
            int srcH = src.Y1 - src.Y0;
            if (srcH <= 0 || src.X1 <= src.X0) return window;
            // dst.Y0 为顶端 GL Y，dst.Y1 为底端 GL Y（dst.Y0 > dst.Y1 时上下翻转）
            for (int row = 0; row < srcH; row++)
            {
                int srcY = src.Y0 + row;
                int glY = dst.Y0 - 1 - row;
                if (glY < 0 || glY >= height) continue; // 超出默认帧缓冲可见区 [0, height) 被裁剪
                int winY = height - 1 - glY;            // 左上角行号
                int rowStart = winY * width;
                for (int x = src.X0; x < src.X1 && x < width; x++)
                    window[rowStart + x] = SourcePixel(x, srcY);
            }
            return window;
        }

        // 1. 复现原版缺陷（2560x2560 顶对齐）：顶部 320 行对应源图 1120..1439，下方 1120 行全黑，左标记落在 (24,152)，绿条落在 310..319
        var (legacySrc, legacyDst) = GlesCoordinates.PresentBlitRects(
            width, height,
            GlesCoordinates.ResolvePresentationRect(new PixelSize(width, height), new PixelSize(2560, 2560), hostRegion: null));
        uint[] legacyWindow = SimulateBlit(legacySrc, legacyDst);
        int blackPixels = 0;
        int shiftedMatchPixels = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint p = legacyWindow[y * width + x];
                if (y < 320)
                {
                    if (p == SourcePixel(x, y + 1120)) shiftedMatchPixels++;
                }
                else if (p == 0)
                {
                    blackPixels++;
                }
            }
        }
        Assert.Equal(819_200, shiftedMatchPixels);
        Assert.Equal(2_867_200, blackPixels);
        Assert.Equal(0xFFB2B200u, legacyWindow[152 * width + 24]);        // 左标记上移到 (24, 152)
        Assert.Equal(0xFF00FF00u, legacyWindow[310 * width + 100]);       // 绿条位于 310..319
        Assert.Equal(0xFF00FF00u, legacyWindow[319 * width + 100]);
        Assert.Equal(0u, legacyWindow[320 * width + 100]);                // 第 320 行起全黑

        // 2. 修复路径（BottomLeft 有效呈现区域 2560x1440）：全窗 3,686,400 像素与源图差异为 0，零黑行
        var region = new SurfacePresentationRegion(new PixelRect(0, 0, width, height), SurfaceOrigin.BottomLeft, clampToSurface: true);
        var (fixedSrc, fixedDst) = GlesCoordinates.PresentBlitRects(
            width, height,
            GlesCoordinates.ResolvePresentationRect(new PixelSize(width, height), new PixelSize(2560, 2560), region));
        uint[] fixedWindow = SimulateBlit(fixedSrc, fixedDst);
        int diffPixels = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (fixedWindow[y * width + x] != SourcePixel(x, y))
                    diffPixels++;
        Assert.Equal(0, diffPixels);
        Assert.Equal(0xFF0000FFu, fixedWindow[0 * width + 100]);          // 顶部红条第 0 行
        Assert.Equal(0xFFB2B200u, fixedWindow[1272 * width + 24]);        // 左标记回到 (24, 1272)
        Assert.Equal(0xFF00FF00u, fixedWindow[1439 * width + 100]);       // 底部绿条第 1439 行
    }
}
