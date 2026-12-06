using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>
/// 真实 Metal GPU 验收测试：<see cref="GpuPipelineKind.PerspectiveQuad"/> 透视校正与边缘抗锯齿、
/// <see cref="QuadPaint.Unpremultiplied"/>、以及真实 <c>IOSurface</c> 零拷贝导入与 <c>MTLSharedEvent</c> 同步。
/// </summary>
public unsafe class MetalPerspectiveAndInteropTests
{
    static GpuDevice Device => MetalTestSupport.Backend.Device;

    static void Near(int expected, int actual, int tolerance = 1) =>
        Assert.InRange(actual, expected - tolerance, expected + tolerance);

    static byte[] Read(GpuTexture texture, PixelRect rect)
    {
        GpuReadback rb;
        using (var cl = Device.BeginCommands())
        {
            rb = cl.ReadTexture(texture, rect);
            cl.Submit().Wait();
        }
        using (rb)
        {
            var data = new byte[rb.RowBytes * rb.Size.Height];
            rb.CopyTo(data, rb.RowBytes);
            return data;
        }
    }

    [Fact]
    public void Perspective_quad_data_layout_matches_shader_contract()
    {
        Assert.Equal(GpuPerspectiveQuadInstance.SizeInBytes, Unsafe.SizeOf<GpuPerspectiveQuadInstance>());
        Assert.Equal(128, Unsafe.SizeOf<GpuPerspectiveQuadInstance>());
        string[] fields = { "V0", "V1", "V2", "V3", "VCoord", "TexClamp", "Clip", "Params" };
        for (int i = 0; i < fields.Length; i++)
            Assert.Equal(i * 16, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(fields[i]));
        Assert.Equal(115UL, Mtl.PixelFormat(GpuTextureFormat.Rgba16Float));
    }

    [MetalFact]
    public void Device_reports_perspective_capability_and_interop_info()
    {
        lock (MetalTestSupport.Lock)
        {
            Assert.True(Device.Capabilities.SupportsPerspectiveQuad);
            var info = Device.GetInteropInfo();
            Assert.NotNull(info);
            Assert.Contains(ExternalGpuHandleKind.IOSurface, info!.SupportedHandleKinds);
            Assert.Contains(ExternalGpuSyncKind.MetalSharedEvent, info.SupportedSyncKinds);
            Assert.Contains(ExternalGpuSyncKind.ImplicitSameQueue, info.SupportedSyncKinds);
            Assert.NotEqual(0, info.NativeDeviceHandle);
            Assert.Equal(((MetalDevice)Device).Handle, (IntPtr)info.NativeDeviceHandle);
        }
    }

    [MetalFact]
    public void PerspectiveQuad_renders_perspective_correct_trapezoid_with_antialiased_edges()
    {
        lock (MetalTestSupport.Lock)
        {
            // 4×4 彩色纹理：上半 (v=0..1) 为纯红，下半 (v=2..3) 为纯蓝；左半/右半另以绿色通道区分，
            // 用于同时验证纵向 1/w 透视校正与横向插值。
            using var src = Device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var texData = new byte[4 * 4 * 4];
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int o = (y * 4 + x) * 4;
                    bool top = y < 2;
                    bool right = x >= 2;
                    texData[o + 0] = top ? (byte)255 : (byte)0;
                    texData[o + 1] = right ? (byte)128 : (byte)0;
                    texData[o + 2] = top ? (byte)0 : (byte)255;
                    texData[o + 3] = 255;
                }
            }

            using var targetAA = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var targetHard = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));

            // 梯形：顶边 (20,8)-(44,8) w=3（远），底边 (8,56)-(56,56) w=1（近）。
            // 真透视下 v=2 分界线位于 y = 8 + 0.25*48 = 20（而非仿射中点 y = 32）：
            //   y=14 -> v=1.2 (红), y=26 -> v=2.57 (蓝！仿射此处仍是红), y=44 -> v=3.6 (蓝)。
            const float wTop = 3f;
            const float wBot = 1f;
            var instAA = new GpuPerspectiveQuadInstance
            {
                V0 = new Vector4(20f * wTop, 8f * wTop, 0f, wTop),
                V1 = new Vector4(44f * wTop, 8f * wTop, 4f, wTop),
                V2 = new Vector4(8f * wBot, 56f * wBot, 0f, wBot),
                V3 = new Vector4(56f * wBot, 56f * wBot, 4f, wBot),
                VCoord = new Vector4(0f, 0f, 4f, 4f),
                TexClamp = new Vector4(0f, 0f, 3f, 3f),
                Clip = Vector4.Zero,
                Params = new Vector4(1f, 0f, 0f, 1f), // opacity=1, SrcOver, nearest+premul, edgeAA=1
            };
            var instHard = instAA;
            instHard.Params = new Vector4(1f, 0f, 0f, 0f); // edgeAA=0

            var uniforms = new GpuQuadUniforms { Target = new Vector4(0f, 0f, 2f / 64f, 2f / 64f) };
            var clipDummy = new GpuClipShape();

            using (var cl = Device.BeginCommands())
            {
                cl.UploadTexture(src, new PixelRect(0, 0, 4, 4), texData, 4 * 4);
                var rangeAA = cl.Upload(MemoryMarshal.AsBytes(new[] { instAA }.AsSpan()));
                var rangeHard = cl.Upload(MemoryMarshal.AsBytes(new[] { instHard }.AsSpan()));
                var clipRange = cl.Upload(MemoryMarshal.AsBytes(new[] { clipDummy }.AsSpan()));

                void DrawInto(GpuTexture target, GpuBufferRange instRange)
                {
                    var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                    pass.SetPipeline(GpuPipelineKind.PerspectiveQuad, GpuBlendState.PremultipliedOver);
                    pass.SetBuffer(GpuQuadUniforms.InstanceSlot, instRange);
                    pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, clipRange);
                    pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                    pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, src);
                    pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
                    pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
                    pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                    pass.End();
                }

                DrawInto(targetAA, rangeAA);
                DrawInto(targetHard, rangeHard);
                cl.Submit().Wait();
            }

            var pxAA = Read(targetAA, new PixelRect(0, 0, 64, 64));
            var pxHard = Read(targetHard, new PixelRect(0, 0, 64, 64));

            (byte R, byte G, byte B, byte A) Px(byte[] buf, int x, int y)
            {
                int o = (y * 64 + x) * 4;
                return (buf[o], buf[o + 1], buf[o + 2], buf[o + 3]);
            }

            // 梯形外部保持透明
            Assert.Equal((0, 0, 0, 0), Px(pxAA, 4, 14));
            Assert.Equal((0, 0, 0, 0), Px(pxAA, 60, 14));
            Assert.Equal((0, 0, 0, 0), Px(pxAA, 32, 4));

            // 透视校正验证：
            // y=14, x=26（左半、上区）：纯红 (255, 0, 0, 255)
            Assert.Equal((255, 0, 0, 255), Px(pxAA, 26, 14));
            // y=14, x=38（右半、上区）：红+绿 (255, 128, 0, 255)
            Assert.Equal((255, 128, 0, 255), Px(pxAA, 38, 14));
            // y=26, x=26（在仿射中点 y=32 之上，但真透视 v=2.57 > 2）：必须为纯蓝！
            Assert.Equal((0, 0, 255, 255), Px(pxAA, 26, 26));
            // y=26, x=38（右半、下区）：蓝+绿 (0, 128, 255, 255)
            Assert.Equal((0, 128, 255, 255), Px(pxAA, 38, 26));
            // y=44, x=20（左半、下区）：纯蓝
            Assert.Equal((0, 0, 255, 255), Px(pxAA, 20, 44));

            // 斜边抗锯齿验证：左斜边 x(y) = 20 - 0.25*(y - 8)，在 y=10 (p.y=10.5) 处 x=19.375，
            // 像素 x=19 (p.x=19.5) 距斜边 0.125px，理论覆盖率 ≈ 0.625 (alpha ≈ 159)。
            var edgeAA = Px(pxAA, 19, 10);
            var edgeHard = Px(pxHard, 19, 10);
            Assert.Equal(255, edgeHard.A);
            Assert.InRange(edgeAA.A, 140, 180);
            Assert.True(edgeAA.A < edgeHard.A, $"Expected antialiased edge alpha ({edgeAA.A}) < hard edge alpha ({edgeHard.A}).");
        }
    }

    [MetalFact]
    public void PerspectiveQuad_supports_unpremultiplied_opacity_and_analytic_clip()
    {
        lock (MetalTestSupport.Lock)
        {
            using var src = Device.CreateTexture(new GpuTextureDesc(2, 2, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            // 非预乘 RGBA：(200, 100, 40, 128)
            var texData = new byte[2 * 2 * 4];
            for (int i = 0; i < 4; i++)
            {
                texData[i * 4 + 0] = 200;
                texData[i * 4 + 1] = 100;
                texData[i * 4 + 2] = 40;
                texData[i * 4 + 3] = 128;
            }
            using var target = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));

            var inst = new GpuPerspectiveQuadInstance
            {
                V0 = new Vector4(0f, 0f, 0f, 1f),
                V1 = new Vector4(16f, 0f, 2f, 1f),
                V2 = new Vector4(0f, 16f, 0f, 1f),
                V3 = new Vector4(16f, 16f, 2f, 1f),
                VCoord = new Vector4(0f, 0f, 2f, 2f),
                TexClamp = new Vector4(0f, 0f, 1f, 1f),
                Clip = new Vector4(0f, 0f, 0f, 1f), // 解析裁剪形状 #1
                Params = new Vector4(0.5f, 0f, 2f, 0f), // opacity=0.5, SrcOver, unpremultiplied (bit1), edgeAA=0
            };
            var clip = new GpuClipShape { Rect = new Vector4(4f, 4f, 12f, 12f) };
            var uniforms = new GpuQuadUniforms { Target = new Vector4(0f, 0f, 2f / 16f, 2f / 16f) };

            using (var cl = Device.BeginCommands())
            {
                cl.UploadTexture(src, new PixelRect(0, 0, 2, 2), texData, 2 * 4);
                var instRange = cl.Upload(MemoryMarshal.AsBytes(new[] { inst }.AsSpan()));
                var clipRange = cl.Upload(MemoryMarshal.AsBytes(new[] { clip }.AsSpan()));
                var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                pass.SetPipeline(GpuPipelineKind.PerspectiveQuad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, instRange);
                pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, clipRange);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, src);
                pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
                pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                cl.Submit().Wait();
            }

            var px = Read(target, new PixelRect(0, 0, 16, 16));
            // 裁剪外为透明黑
            Assert.Equal(0, px[(2 * 16 + 2) * 4 + 3]);
            // 裁剪内：(200, 100, 40) * (128/255) * 0.5 ≈ (50, 25, 10), alpha = 128 * 0.5 = 64
            int o = (8 * 16 + 8) * 4;
            Near(50, px[o + 0]);
            Near(25, px[o + 1]);
            Near(10, px[o + 2]);
            Near(64, px[o + 3]);
        }
    }

    [MetalFact]
    public void IOSurface_zero_copy_import_renders_exact_pixels_and_supports_unpremultiplied()
    {
        lock (MetalTestSupport.Lock)
        {
            const int W = 8, H = 8;
            IntPtr surface = MacIOSurface.CreateRgba8(W, H);
            Assert.NotEqual(IntPtr.Zero, surface);
            try
            {
                // 写入已知 RGBA 像素（含半透明非预乘像素以便验证 Unpremultiplied 标志）
                var expected = new byte[W * H * 4];
                MacIOSurface.Lock(surface);
                try
                {
                    byte* baseAddr = (byte*)MacIOSurface.GetBaseAddress(surface);
                    int stride = (int)MacIOSurface.GetBytesPerRow(surface);
                    Assert.True(stride >= W * 4);
                    for (int y = 0; y < H; y++)
                    {
                        for (int x = 0; x < W; x++)
                        {
                            byte r = (byte)(20 + x * 28);
                            byte g = (byte)(16 + y * 30);
                            byte b = (byte)(((x + y) & 1) == 0 ? 220 : 60);
                            byte a = (x < 4) ? (byte)255 : (byte)128;
                            int idx = (y * W + x) * 4;
                            expected[idx + 0] = r;
                            expected[idx + 1] = g;
                            expected[idx + 2] = b;
                            expected[idx + 3] = a;
                            byte* dst = baseAddr + y * stride + x * 4;
                            dst[0] = r;
                            dst[1] = g;
                            dst[2] = b;
                            dst[3] = a;
                        }
                    }
                }
                finally
                {
                    MacIOSurface.Unlock(surface);
                }

                using var imported = Device.ImportExternalTexture(new ExternalGpuTextureDesc
                {
                    HandleKind = ExternalGpuHandleKind.IOSurface,
                    Handle = surface,
                    Width = W,
                    Height = H,
                    Format = ExternalGpuPixelFormat.Rgba8Unorm,
                    TopLeftOrigin = true,
                    IsPremultiplied = true,
                    OwnsHandle = false,
                });
                Assert.Equal(W, imported.Width);
                Assert.Equal(H, imported.Height);
                Assert.Equal(GpuTextureFormat.Rgba8Unorm, imported.Format);

                using var targetRaw = Device.CreateTexture(new GpuTextureDesc(W, H, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                using var targetPremul = Device.CreateTexture(new GpuTextureDesc(W, H, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));

                // 1) 直接采样（假定已预乘，Replace 写出，应逐字节完全一致）
                var instRaw = new GpuQuadInstance
                {
                    Bounds = new Vector4(0, 0, W, H),
                    Shape = new Vector4(0, 0, W, H),
                    Paint0 = new Vector4(1, 0, 0, 0),
                    Paint1 = new Vector4(0, 1, 0, 1), // opacity = 1
                    Extra = new Vector4(0, 0, W - 1, H - 1),
                    Kinds = new QuadKinds { Shape = QuadShape.Rect, Paint = QuadPaint.Image },
                };
                // 2) 带 QuadPaint.Unpremultiplied（512u）标志：shader 将 rgb *= a
                var instPremul = instRaw;
                instPremul.Kinds = new QuadKinds { Shape = QuadShape.Rect, Paint = QuadPaint.Image | QuadPaint.Unpremultiplied };

                var uniforms = new GpuQuadUniforms { Target = new Vector4(0, 0, 2f / W, 2f / H) };
                var clipDummy = new GpuClipShape();

                using (var cl = Device.BeginCommands())
                {
                    var rangeRaw = cl.Upload(MemoryMarshal.AsBytes(new[] { instRaw }.AsSpan()));
                    var rangePremul = cl.Upload(MemoryMarshal.AsBytes(new[] { instPremul }.AsSpan()));
                    var clipRange = cl.Upload(MemoryMarshal.AsBytes(new[] { clipDummy }.AsSpan()));

                    void DrawQuad(GpuTexture target, GpuBufferRange instRange, GpuPipelineKind pipeline)
                    {
                        var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                        pass.SetPipeline(pipeline, GpuBlendState.Replace);
                        pass.SetBuffer(GpuQuadUniforms.InstanceSlot, instRange);
                        pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, clipRange);
                        pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                        pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, dummy);
                        pass.SetTexture(GpuQuadUniforms.GradientTextureSlot, imported);
                        pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
                        pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
                        pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                        pass.End();
                    }

                    DrawQuad(targetRaw, rangeRaw, GpuPipelineKind.Quad);
                    DrawQuad(targetPremul, rangePremul, GpuPipelineKind.Quad);
                    cl.Submit().Wait();
                }

                var actualRaw = Read(targetRaw, new PixelRect(0, 0, W, H));
                Assert.Equal(expected, actualRaw);

                var actualPremul = Read(targetPremul, new PixelRect(0, 0, W, H));
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        int idx = (y * W + x) * 4;
                        float a = expected[idx + 3] / 255f;
                        Near((int)MathF.Round(expected[idx + 0] * a), actualPremul[idx + 0]);
                        Near((int)MathF.Round(expected[idx + 1] * a), actualPremul[idx + 1]);
                        Near((int)MathF.Round(expected[idx + 2] * a), actualPremul[idx + 2]);
                        Assert.Equal(expected[idx + 3], actualPremul[idx + 3]);
                    }
                }
            }
            finally
            {
                ObjC.CFRelease(surface);
            }
        }
    }

    [MetalFact]
    public void IOSurface_import_supports_owned_handle_and_validates_arguments()
    {
        lock (MetalTestSupport.Lock)
        {
            Assert.Throws<GpuInteropException>(() => Device.ImportExternalTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
                Handle = 1,
                Width = 4,
                Height = 4,
            }));
            Assert.Throws<GpuInteropException>(() => Device.ImportExternalTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.IOSurface,
                Handle = 0,
                Width = 4,
                Height = 4,
            }));
            Assert.Throws<GpuInteropException>(() => Device.ImportExternalTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.IOSurface,
                Handle = 1,
                Width = 0,
                Height = 4,
            }));

            // OwnsHandle = true：Dispose 时应自动 CFRelease 底层 IOSurface
            IntPtr surface = MacIOSurface.CreateRgba8(4, 4);
            Assert.NotEqual(IntPtr.Zero, surface);
            using var owned = Device.ImportExternalTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.IOSurface,
                Handle = surface,
                Width = 4,
                Height = 4,
                Format = ExternalGpuPixelFormat.Rgba8Unorm,
                OwnsHandle = true,
            });
            Assert.Equal(GpuTextureFormat.Rgba8Unorm, owned.Format);
        }
    }

    [MetalFact]
    public void MetalSharedEvent_sync_encodes_wait_and_signal_on_command_buffer()
    {
        lock (MetalTestSupport.Lock)
        {
            var metalDevice = (MetalDevice)Device;
            IntPtr sharedEvent = ObjC.Send(metalDevice.Handle, ObjC.Sel("newSharedEvent"));
            Assert.NotEqual(IntPtr.Zero, sharedEvent);
            try
            {
                // 预置事件值为 1，使 command buffer 的 wait(1) 可立即满足，随后在渲染通道结束前/提交前 signal(2)
                ObjC.SendVoid(sharedEvent, ObjC.Sel("setSignaledValue:"), 1UL);
                using var target = Device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                var sync = new ExternalGpuFrameSync
                {
                    Kind = ExternalGpuSyncKind.MetalSharedEvent,
                    SyncHandle = sharedEvent,
                    AcquireKey = 1,
                    ReleaseKey = 2,
                };

                using (var cl = Device.BeginCommands())
                {
                    Assert.True(cl.AcquireExternalSync(target, sync));
                    var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 1, 0, 1)));
                    // 在渲染通道打开期间调用 ReleaseExternalSync 也应安全延后到通道结束/提交前编码
                    cl.ReleaseExternalSync(target, sync);
                    pass.End();
                    cl.Submit().Wait();
                }

                ulong signaled = ObjC.SendULong(sharedEvent, ObjC.Sel("signaledValue"));
                Assert.Equal(2UL, signaled);
            }
            finally
            {
                ObjC.Release(sharedEvent);
            }
        }
    }

    [MetalFact]
    public void Rgba16Float_texture_can_be_created_and_cleared()
    {
        lock (MetalTestSupport.Lock)
        {
            using var hdr = Device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba16Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            Assert.Equal(GpuTextureFormat.Rgba16Float, hdr.Format);
            Assert.Equal(8, GpuTexture.BytesPerPixel(hdr.Format));
            using (var cl = Device.BeginCommands())
            {
                cl.BeginRenderPass(new GpuRenderPassDesc(hdr, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 1))).End();
                cl.Submit().Wait();
            }
            var px = Read(hdr, new PixelRect(0, 0, 4, 4));
            Assert.Equal(4 * 4 * 8, px.Length);
            // Half(1.0) = 0x3C00, Half(0.5) = 0x3800, Half(0.0) = 0x0000
            Assert.Equal((Half)1.0f, BitConverter.ToHalf(px, 0));
            Assert.Equal((Half)0.5f, BitConverter.ToHalf(px, 2));
            Assert.Equal((Half)0.0f, BitConverter.ToHalf(px, 4));
            Assert.Equal((Half)1.0f, BitConverter.ToHalf(px, 6));
        }
    }

    [MetalFact]
    public void PushPerspectiveLayer_Metal_GPU_matches_Software_end_to_end()
    {
        lock (MetalTestSupport.Lock)
        {
            const int W = 128, H = 96;
            // CSS 风格 3D 透视旋转（绕卡片中心 rotateY(35deg) + perspective(400px)）
            var center = Matrix4x4.CreateTranslation(64f, 48f, 0f);
            var invCenter = Matrix4x4.CreateTranslation(-64f, -48f, 0f);
            var persp = Matrix4x4.Identity;
            persp.M34 = -1f / 400f;
            var transform = invCenter * Matrix4x4.CreateRotationY(35f * MathF.PI / 180f) * persp * center;

            var ctx = new DrawingContext();
            ctx.FillRect(new Rect(0, 0, W, H), new Color(0.08f, 0.09f, 0.12f, 1f));
            ctx.PushPerspectiveLayer(transform, new LayerOptions(1f, BlendMode.SrcOver, new Rect(24, 16, 80, 64)), backfaceHidden: true);
            ctx.FillRect(new Rect(24, 16, 40, 32), new Color(0.95f, 0.25f, 0.2f, 1f));
            ctx.FillRect(new Rect(64, 16, 40, 32), new Color(0.2f, 0.85f, 0.3f, 1f));
            ctx.FillRect(new Rect(24, 48, 40, 32), new Color(0.2f, 0.45f, 0.95f, 1f));
            ctx.FillRect(new Rect(64, 48, 40, 32), new Color(0.95f, 0.8f, 0.15f, 1f));
            ctx.PopLayer();
            var dl = ctx.Finish();

            var full = new PixelRect(0, 0, W, H);
            var swPixels = new byte[W * H * 4];
            var gpuPixels = new byte[W * H * 4];

            using var swBackend = new SoftwareRenderBackend();
            using var swTarget = swBackend.CreateOffscreenTarget(new PixelSize(W, H), 1.0);
            swTarget.Render(dl, new RenderOptions(Color.Transparent));
            swTarget.ReadPixels(full, swPixels, PixelFormat.Rgba8888);

            using var gpuTarget = MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(W, H), 1.0);
            gpuTarget.Render(dl, new RenderOptions(Color.Transparent));
            gpuTarget.ReadPixels(full, gpuPixels, PixelFormat.Rgba8888);

            int interiorChecked = 0;
            int interiorMismatches = 0;
            // 校验透视后内部四象限颜色与软件光栅化一致（排除边界抗锯齿过渡像素）
            for (int y = 24; y < H - 24; y++)
            {
                for (int x = 36; x < W - 36; x++)
                {
                    int off = (y * W + x) * 4;
                    int dr = Math.Abs(swPixels[off + 0] - gpuPixels[off + 0]);
                    int dg = Math.Abs(swPixels[off + 1] - gpuPixels[off + 1]);
                    int db = Math.Abs(swPixels[off + 2] - gpuPixels[off + 2]);
                    int da = Math.Abs(swPixels[off + 3] - gpuPixels[off + 3]);
                    interiorChecked++;
                    if (Math.Max(Math.Max(dr, dg), Math.Max(db, da)) > 8)
                        interiorMismatches++;
                }
            }
            Assert.True(interiorChecked > 500);
            Assert.True(interiorMismatches < interiorChecked * 0.05,
                $"Metal PerspectiveQuad interior mismatch rate too high: {interiorMismatches}/{interiorChecked}");
        }
    }

    [MetalFact]
    public void MetalRenderBackend_GetFeature_and_DrawGpuSurface_zero_copy_end_to_end()
    {
        lock (MetalTestSupport.Lock)
        {
            using var metalBackend = MetalRenderer.TryCreate();
            Assert.NotNull(metalBackend);
            var interop = metalBackend.GetFeature<GpuInteropFeature>();
            Assert.NotNull(interop);
            Assert.True(interop.IsAvailable);
            Assert.Equal("Metal", interop.BackendApi);
            Assert.Contains(ExternalGpuHandleKind.IOSurface, interop.SupportedHandleKinds);
            Assert.Contains(ExternalGpuSyncKind.MetalSharedEvent, interop.SupportedSyncKinds);

            const int W = 16, H = 16;
            IntPtr iosurface = MacIOSurface.CreateRgba8(W, H);
            Assert.NotEqual(IntPtr.Zero, iosurface);
            IntPtr sharedEvent = ObjC.Send(metalBackend.Device.Handle, ObjC.Sel("newSharedEvent"));
            Assert.NotEqual(IntPtr.Zero, sharedEvent);
            try
            {
                MacIOSurface.Lock(iosurface);
                try
                {
                    byte* basePtr = (byte*)MacIOSurface.GetBaseAddress(iosurface);
                    int stride = (int)MacIOSurface.GetBytesPerRow(iosurface);
                    for (int y = 0; y < H; y++)
                    {
                        byte* row = basePtr + y * stride;
                        for (int x = 0; x < W; x++)
                        {
                            // 非预乘纯亮紫（200, 50, 250, 128），期望着色器预乘后约 (100, 25, 125, 128)
                            row[x * 4 + 0] = 200;
                            row[x * 4 + 1] = 50;
                            row[x * 4 + 2] = 250;
                            row[x * 4 + 3] = 128;
                        }
                    }
                }
                finally
                {
                    MacIOSurface.Unlock(iosurface);
                }

                ObjC.SendVoid(sharedEvent, ObjC.Sel("setSignaledValue:"), 10UL);

                using var imported = interop.ImportTexture(new ExternalGpuTextureDesc
                {
                    HandleKind = ExternalGpuHandleKind.IOSurface,
                    Handle = iosurface,
                    Width = W,
                    Height = H,
                    Format = ExternalGpuPixelFormat.Rgba8Unorm,
                    TopLeftOrigin = true,
                    IsPremultiplied = false,
                    OwnsHandle = false,
                });

                using var surface = interop.CreateSurface();
                bool consumed = false;
                var sync = new ExternalGpuFrameSync
                {
                    Kind = ExternalGpuSyncKind.MetalSharedEvent,
                    SyncHandle = sharedEvent,
                    AcquireKey = 10,
                    ReleaseKey = 11,
                };
                surface.Present(imported, sync, onConsumed: () => consumed = true);

                var ctx = new DrawingContext();
                ctx.DrawGpuSurface(surface, new Rect(0, 0, W, H), ImageSampling.Nearest, 1f);
                var dl = ctx.Finish();

                using var target = metalBackend.CreateOffscreenTarget(new PixelSize(W, H), 1.0);
                target.Render(dl, new RenderOptions(Color.Transparent));
                var pixels = new byte[W * H * 4];
                target.ReadPixels(new PixelRect(0, 0, W, H), pixels, PixelFormat.Rgba8888);

                Assert.True(consumed);
                Assert.Equal(11UL, ObjC.SendULong(sharedEvent, ObjC.Sel("signaledValue")));
                int off = ((H / 2) * W + (W / 2)) * 4;
                Near(100, pixels[off + 0], 2);
                Near(25, pixels[off + 1], 2);
                Near(125, pixels[off + 2], 2);
                Near(128, pixels[off + 3], 2);
            }
            finally
            {
                ObjC.Release(sharedEvent);
                ObjC.CFRelease(iosurface);
            }
        }
    }

    /// <summary>最小裸 P/Invoke 封装 macOS IOSurface.framework + CoreFoundation，用于零拷贝 GPU 验收测试。</summary>
    static unsafe class MacIOSurface
    {
        const string IOSurfaceLib = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
        const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        const int KCFNumberSInt32Type = 3;
        const uint KCFStringEncodingUTF8 = 0x08000100;

        [DllImport(IOSurfaceLib)] static extern IntPtr IOSurfaceCreate(IntPtr properties);
        [DllImport(IOSurfaceLib)] static extern int IOSurfaceLock(IntPtr buffer, uint options, out uint seed);
        [DllImport(IOSurfaceLib)] static extern int IOSurfaceUnlock(IntPtr buffer, uint options, out uint seed);
        [DllImport(IOSurfaceLib)] static extern IntPtr IOSurfaceGetBaseAddress(IntPtr buffer);
        [DllImport(IOSurfaceLib)] static extern UIntPtr IOSurfaceGetBytesPerRow(IntPtr buffer);

        [DllImport(CoreFoundationLib)] static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallBacks, IntPtr valueCallBacks);
        [DllImport(CoreFoundationLib)] static extern void CFDictionarySetValue(IntPtr dict, IntPtr key, IntPtr value);
        [DllImport(CoreFoundationLib)] static extern IntPtr CFNumberCreate(IntPtr allocator, int theType, void* valuePtr);
        [DllImport(CoreFoundationLib)] static extern IntPtr CFStringCreateWithBytes(IntPtr allocator, byte* bytes, nint numBytes, uint encoding, byte isExternalRepresentation);
        [DllImport(CoreFoundationLib)] static extern void CFRelease(IntPtr cf);

        static readonly IntPtr s_cfLib = NativeLibrary.Load(CoreFoundationLib);
        static readonly IntPtr s_keyCallBacks = NativeLibrary.GetExport(s_cfLib, "kCFTypeDictionaryKeyCallBacks");
        static readonly IntPtr s_valueCallBacks = NativeLibrary.GetExport(s_cfLib, "kCFTypeDictionaryValueCallBacks");

        public static IntPtr CreateRgba8(int width, int height)
        {
            IntPtr dict = CFDictionaryCreateMutable(IntPtr.Zero, 4, s_keyCallBacks, s_valueCallBacks);
            if (dict == IntPtr.Zero) return IntPtr.Zero;
            IntPtr kWidth = CfStr("IOSurfaceWidth");
            IntPtr kHeight = CfStr("IOSurfaceHeight");
            IntPtr kBpe = CfStr("IOSurfaceBytesPerElement");
            IntPtr kBpr = CfStr("IOSurfaceBytesPerRow");
            IntPtr vWidth = CfInt32(width);
            IntPtr vHeight = CfInt32(height);
            IntPtr vBpe = CfInt32(4);
            IntPtr vBpr = CfInt32(width * 4);
            try
            {
                CFDictionarySetValue(dict, kWidth, vWidth);
                CFDictionarySetValue(dict, kHeight, vHeight);
                CFDictionarySetValue(dict, kBpe, vBpe);
                CFDictionarySetValue(dict, kBpr, vBpr);
                return IOSurfaceCreate(dict);
            }
            finally
            {
                CFRelease(vBpr);
                CFRelease(vBpe);
                CFRelease(vHeight);
                CFRelease(vWidth);
                CFRelease(kBpr);
                CFRelease(kBpe);
                CFRelease(kHeight);
                CFRelease(kWidth);
                CFRelease(dict);
            }
        }

        public static void Lock(IntPtr surface)
        {
            int r = IOSurfaceLock(surface, 0, out _);
            if (r != 0) throw new InvalidOperationException($"IOSurfaceLock failed with {r}.");
        }

        public static void Unlock(IntPtr surface)
        {
            int r = IOSurfaceUnlock(surface, 0, out _);
            if (r != 0) throw new InvalidOperationException($"IOSurfaceUnlock failed with {r}.");
        }

        public static IntPtr GetBaseAddress(IntPtr surface) => IOSurfaceGetBaseAddress(surface);
        public static ulong GetBytesPerRow(IntPtr surface) => (ulong)IOSurfaceGetBytesPerRow(surface);

        static IntPtr CfInt32(int value) => CFNumberCreate(IntPtr.Zero, KCFNumberSInt32Type, &value);

        static IntPtr CfStr(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            fixed (byte* p = bytes)
                return CFStringCreateWithBytes(IntPtr.Zero, p, bytes.Length, KCFStringEncodingUTF8, 0);
        }
    }
}
