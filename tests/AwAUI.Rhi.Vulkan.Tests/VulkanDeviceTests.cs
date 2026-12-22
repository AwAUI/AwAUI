using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan;

namespace AwAUI.Rhi.Vulkan.Tests;

/// <summary>RHI 层面的 Vulkan 冒烟测试：设备能力、清屏、上传/拷贝/回读、特化管线、多帧环形复用与设备丢失回退。</summary>
public class VulkanDeviceTests
{
    static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);

    static GpuDevice Device => VulkanTestSupport.Backend.Device;

    static byte[] Read(GpuTexture texture, PixelRect rect)
    {
        GpuReadback readback;
        using (var commands = Device.BeginCommands())
        {
            readback = commands.ReadTexture(texture, rect);
            commands.Submit().Wait();
        }
        using (readback)
        {
            var data = new byte[readback.RowBytes * readback.Size.Height];
            readback.CopyTo(data, readback.RowBytes);
            return data;
        }
    }

    [VulkanFact]
    public void Device_reports_name_api_and_capabilities()
    {
        lock (VulkanTestSupport.Lock)
        {
            Assert.Equal("Vulkan", Device.Api);
            Assert.False(string.IsNullOrEmpty(Device.Name));
            Assert.True(Device.Capabilities.MaxTextureSize >= 2048);
            Assert.True(Device.Capabilities.SupportsFusedFilterLayer);
            Assert.True(Device.Capabilities.SupportsSpecializedPipelines);
            Assert.True(Device.Capabilities.SupportsPerspectiveQuad);

            var interop = Device.GetInteropInfo();
            Assert.NotNull(interop);
            Assert.NotEqual(0, interop!.NativeDeviceHandle);
            Assert.Contains(ExternalGpuSyncKind.ImplicitSameQueue, interop.SupportedSyncKinds);
        }
    }

    [VulkanFact]
    public void Quad_image_unpremultiplied_and_perspective_quad_render_accurately()
    {
        lock (VulkanTestSupport.Lock)
        {
            // 1. 验证 QuadPaint.Image | QuadPaint.Unpremultiplied：直通 alpha (255, 0, 0, 128) 转预乘 (128, 0, 0, 128)
            using var srcTex = Device.CreateTexture(new GpuTextureDesc(2, 2, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var dstTex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.Sampled));

            byte[] straightRedHalfAlpha =
            {
                255, 0, 0, 128, 255, 0, 0, 128,
                255, 0, 0, 128, 255, 0, 0, 128,
            };

            var imgInst = new GpuQuadInstance
            {
                Bounds = new(0, 0, 4, 4),
                Shape = new(0, 0, 4, 4),
                Paint0 = new(0.5f, 0, 0, 0),
                Paint1 = new(0, 0.5f, 0, 1f),
                Extra = new(0, 0, 1, 1),
                Kinds = new QuadKinds { Shape = QuadShape.Rect, Paint = QuadPaint.Image | QuadPaint.Unpremultiplied },
            };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };

            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(srcTex, new PixelRect(0, 0, 2, 2), straightRedHalfAlpha, 8);
                var range = commands.Upload(MemoryMarshal.AsBytes(new[] { imgInst }.AsSpan()));
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(dstTex, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, dummy);
                pass.SetTexture(GpuQuadUniforms.GradientTextureSlot, srcTex);
                pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
                pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                commands.Submit().Wait();
            }

            var imgPixels = Read(dstTex, new PixelRect(1, 1, 1, 1));
            Near(128, imgPixels[0]);
            Assert.Equal(0, imgPixels[1]);
            Assert.Equal(0, imgPixels[2]);
            Near(128, imgPixels[3]);

            // 2. 验证 GpuPipelineKind.PerspectiveQuad（开启 bit1 非预乘转预乘）
            var perspInst = new GpuPerspectiveQuadInstance
            {
                V0 = new(2, 2, 0, 1),
                V1 = new(6, 2, 2, 1),
                V2 = new(2, 6, 0, 1),
                V3 = new(6, 6, 2, 1),
                VCoord = new(0, 0, 2, 2),
                TexClamp = new(0, 0, 1, 1),
                Params = new(1f, 0f, 3f, 0f), // bilinear | unpremultiplied
            };
            using (var commands = Device.BeginCommands())
            {
                var range = commands.Upload(MemoryMarshal.AsBytes(new[] { perspInst }.AsSpan()));
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(dstTex, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                pass.SetPipeline(GpuPipelineKind.PerspectiveQuad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, srcTex);
                pass.SetTexture(GpuQuadUniforms.GradientTextureSlot, dummy);
                pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
                pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                commands.Submit().Wait();
            }

            var perspCenter = Read(dstTex, new PixelRect(4, 4, 1, 1));
            Near(128, perspCenter[0]);
            Assert.Equal(0, perspCenter[1]);
            Assert.Equal(0, perspCenter[2]);
            Near(128, perspCenter[3]);

            var perspOutside = Read(dstTex, new PixelRect(0, 0, 1, 1));
            Assert.Equal(0, perspOutside[3]);

            // 3. 验证非法外部纹理导入在真实设备上抛出 GpuInteropException
            Assert.Throws<GpuInteropException>(() => Device.ImportExternalTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.IOSurface,
                Handle = (nint)1,
                Width = 8,
                Height = 8,
            }));
        }
    }

    [VulkanFact]
    public void Clear_pass_writes_premultiplied_color()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(8, 4, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 0.5f))).End();
                var sub = commands.Submit();
                sub.Wait();
                Assert.True(sub.IsCompleted);
            }
            var pixels = Read(texture, new PixelRect(0, 0, 8, 4));
            Near(128, pixels[0]);
            Near(64, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Near(128, pixels[3]);
        }
    }

    [VulkanFact]
    public void Upload_and_copy_round_trip_with_custom_stride()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var a = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var b = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var data = new byte[5 * 3];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 10 + 1);
            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(a, new PixelRect(2, 3, 4, 3), data, 5);
                commands.CopyTexture(a, new PixelRect(2, 3, 4, 3), b, 10, 11);
                commands.Submit().Wait();
            }
            var pixels = Read(b, new PixelRect(10, 11, 4, 3));
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Assert.Equal(data[y * 5 + x], pixels[y * 4 + x]);
        }
    }

    [VulkanFact]
    public void Quad_and_QuadFast_pipelines_draw_exact_rect_coverage()
    {
        lock (VulkanTestSupport.Lock)
        {
            foreach (var kind in new[] { GpuPipelineKind.Quad, GpuPipelineKind.QuadFast })
            {
                using var texture = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                    GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm,
                    GpuTextureUsage.Sampled));
                var instance = new GpuQuadInstance
                {
                    Bounds = new(1, 1, 7, 7),
                    Shape = new(1.5f, 1, 6, 6.25f),
                    Color = new(0, 0, 1, 1),
                };
                var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };
                using (var commands = Device.BeginCommands())
                {
                    var range = commands.Upload(MemoryMarshal.AsBytes(new[] { instance }.AsSpan()));
                    var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                    pass.SetPipeline(kind, GpuBlendState.PremultipliedOver);
                    pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                    pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                    for (int slot = 0; slot < 4; slot++) pass.SetTexture(slot, dummy);
                    pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                    pass.End();
                    commands.Submit().Wait();
                }
                var pixels = Read(texture, new PixelRect(0, 0, 8, 8));
                int Alpha(int x, int y) => pixels[(y * 8 + x) * 4 + 3];
                Assert.Equal(0, Alpha(0, 0));
                Near(128, Alpha(1, 2));
                Assert.Equal(255, Alpha(3, 3));
                Near(64, Alpha(3, 6));
                Near(32, Alpha(1, 6));
                Assert.Equal(0, Alpha(6, 3));
            }
        }
    }

    [VulkanFact]
    public void Scissor_and_load_action_preserve_and_clip_correctly()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            var instance = new GpuQuadInstance
            {
                Bounds = new(0, 0, 8, 8),
                Shape = new(0, 0, 8, 8),
                Color = new(0, 1, 0, 1),
            };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };

            // Pass 1: clear to red
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0, 0, 1))).End();
                // Pass 2: Load + draw green with scissor (2, 2, 4, 4)
                var range = commands.Upload(MemoryMarshal.AsBytes(new[] { instance }.AsSpan()));
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Load));
                pass.SetPipeline(GpuPipelineKind.QuadFast, GpuBlendState.Replace);
                pass.SetScissor(new PixelRect(2, 2, 4, 4));
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                commands.Submit().Wait();
            }

            var pixels = Read(texture, new PixelRect(0, 0, 8, 8));
            // Outside scissor: still red
            Assert.Equal(255, pixels[(1 * 8 + 1) * 4 + 0]);
            Assert.Equal(0, pixels[(1 * 8 + 1) * 4 + 1]);
            // Inside scissor: green
            Assert.Equal(0, pixels[(3 * 8 + 3) * 4 + 0]);
            Assert.Equal(255, pixels[(3 * 8 + 3) * 4 + 1]);
        }
    }

    [VulkanFact]
    public void Multiple_frames_in_flight_recycle_slots_cleanly()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            GpuSubmission? last = null;
            for (int frame = 0; frame < 10; frame++)
            {
                using var commands = Device.BeginCommands();
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(frame / 10f, 0.25f, 0.5f, 1f)));
                pass.End();
                last = commands.Submit();
            }
            last!.Wait();
            Device.WaitIdle();
            var pixels = Read(texture, new PixelRect(0, 0, 1, 1));
            Near((int)Math.Round(0.9 * 255), pixels[0]);
            Near(64, pixels[1]);
            Near(128, pixels[2]);
            Assert.Equal(255, pixels[3]);
        }
    }

    [VulkanWin32Fact]
    public void Win32_surface_tracks_swapchain_lifetime_and_presented_frames()
    {
        using var window = new TestWindow();
        using var backend = new VulkanRenderBackend();
        var content = new DrawingContext().Finish();
        var options = new RenderOptions(Color.White);
        using (var target = backend.CreateRenderTarget(window))
        {
            Assert.True(window.GpuPresented);
            Assert.Equal(0, window.PresentedFrames);

            target.Render(content, options);
            Assert.Equal(1, window.PresentedFrames);

            window.Unbind();
            Assert.False(window.GpuPresented);
            target.Render(content, options);
            Assert.False(target.LastFramePresented);
            Assert.Equal(1, window.PresentedFrames);

            window.Bind();
            target.Render(content, options);
            Assert.True(window.GpuPresented);
            Assert.Equal(2, window.PresentedFrames);
        }
        Assert.False(window.GpuPresented);
    }

    sealed class TestWindow : NativeSurface, IWin32WindowSurface, IDisposable
    {
        const uint WS_POPUP = 0x80000000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr hwnd);

        public TestWindow() => Bind();
        public override PixelSize Size => new(64, 64);
        public override double Scale => 1;
        public IntPtr Hwnd { get; private set; }
        public bool GpuPresented { get; private set; }
        public int PresentedFrames { get; private set; }

        public void SetGpuPresented(bool active) => GpuPresented = active;
        public void NotifyGpuFramePresented() => PresentedFrames++;

        public void Bind()
        {
            Hwnd = CreateWindowExW(0, "STATIC", "", WS_POPUP, 0, 0, Size.Width, Size.Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, Hwnd);
        }

        public void Unbind()
        {
            if (Hwnd == IntPtr.Zero) return;
            OnReleasing();
            DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }

        public void Dispose() => Unbind();
    }

    [VulkanFact]
    public void Device_loss_is_reported_once_and_triggers_backend_fallback()
    {
        using var isolatedDevice = VulkanDevice.Create();
        int raised = 0;
        isolatedDevice.DeviceLost += () => raised++;

        using var gpu = new GpuRenderBackend(isolatedDevice);
        using var backend = new VulkanRenderBackend(gpu);
        using var target = backend.CreateOffscreenTarget(new PixelSize(32, 32), 1);

        var dc = new DrawingContext();
        dc.FillRect(new Rect(4, 4, 16, 16), new SolidColorBrush(new Color(0, 0, 1, 1)));
        var list = dc.Finish();
        target.Render(list, new RenderOptions(Color.White));
        Assert.False(backend.IsSoftwareFallback);

        backend.SimulateDeviceLoss();
        backend.SimulateDeviceLoss();
        Assert.Equal(1, raised);
        Assert.True(isolatedDevice.IsLost);
        Assert.True(backend.IsSoftwareFallback);
        Assert.Equal(VulkanRenderBackend.DeviceLostCode, backend.FallbackCode);

        // Even if only the corner was invalidated, the first software frame needs the whole scene.
        target.Render(list, new RenderOptions(Color.White, new PixelRect(0, 0, 2, 2)));
        var rgba = new byte[32 * 32 * 4];
        target.ReadPixels(new PixelRect(0, 0, 32, 32), rgba, PixelFormat.Rgba8888);
        int blueOffset = (10 * 32 + 10) * 4;
        Assert.Equal(0, rgba[blueOffset + 0]);
        Assert.Equal(0, rgba[blueOffset + 1]);
        Assert.Equal(255, rgba[blueOffset + 2]);
        Assert.Equal(255, rgba[blueOffset + 3]);
    }

    [VulkanFact]
    public void Same_texture_overlapping_copy_preserves_exact_pixels()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var src = new byte[4 * 4];
            for (int i = 0; i < src.Length; i++) src[i] = (byte)(i + 17);

            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(tex, new PixelRect(0, 0, 4, 4), src, 4);
                // 重叠区域自拷贝：(0,0,4,4) -> (2,1)
                commands.CopyTexture(tex, new PixelRect(0, 0, 4, 4), tex, 2, 1);
                commands.Submit().Wait();
            }

            var copied = Read(tex, new PixelRect(2, 1, 4, 4));
            Assert.Equal(src, copied);
        }
    }

    [VulkanFact]
    public void Coalesced_non_overlapping_and_overlapping_uploads_preserve_order()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var atlas = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var tileA = new byte[] { 10, 11, 12, 13 };
            var tileB = new byte[] { 20, 21, 22, 23 };
            var tileC = new byte[] { 99, 98, 97, 96 };

            using (var commands = Device.BeginCommands())
            {
                // 非重叠上传（合并消除冗余 TRANSFER 屏障）
                commands.UploadTexture(atlas, new PixelRect(0, 0, 2, 2), tileA, 2);
                commands.UploadTexture(atlas, new PixelRect(4, 0, 2, 2), tileB, 2);
                // 与 tileA 重叠上传（必须插入 WAW 屏障并覆盖旧值）
                commands.UploadTexture(atlas, new PixelRect(0, 0, 2, 2), tileC, 2);
                commands.Submit().Wait();
            }

            Assert.Equal(tileC, Read(atlas, new PixelRect(0, 0, 2, 2)));
            Assert.Equal(tileB, Read(atlas, new PixelRect(4, 0, 2, 2)));
        }
    }

    [VulkanFact]
    public void Unsubmitted_command_list_dispose_rolls_back_texture_layout()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

            // 录制但不提交即释放
            using (var aborted = Device.BeginCommands())
            {
                var pass = aborted.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(1, 0, 0, 1)));
                pass.End();
            }

            // 后续正常提交应仍能正确清屏并回读
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(0, 1, 0, 1))).End();
                commands.Submit().Wait();
            }

            var pixels = Read(tex, new PixelRect(0, 0, 2, 2));
            Assert.Equal(0, pixels[0]);
            Assert.Equal(255, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Assert.Equal(255, pixels[3]);
        }
    }

    [VulkanFact]
    public void Readback_pool_reuses_buffers_accurately_across_many_frames()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            for (int i = 0; i < 16; i++)
            {
                byte expectedR = (byte)(i * 15);
                using (var commands = Device.BeginCommands())
                {
                    commands.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(expectedR / 255f, 0.5f, 0.25f, 1f))).End();
                    commands.Submit().Wait();
                }
                var pixels = Read(tex, new PixelRect(0, 0, 8, 8));
                Near(expectedR, pixels[0]);
                Near(128, pixels[1]);
                Near(64, pixels[2]);
                Assert.Equal(255, pixels[3]);
            }
        }
    }

    [VulkanFact]
    public void Upload_and_copy_validate_out_of_bounds_regions()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var commands = Device.BeginCommands();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                commands.UploadTexture(tex, new PixelRect(2, 2, 4, 2), new byte[8], 4));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                commands.CopyTexture(tex, new PixelRect(0, 0, 4, 4), tex, 2, 0));
        }
    }

    /// <summary>
    /// 回归：录制期间释放仍被当前未提交命令缓冲引用的纹理（例如 MaskAtlas.EndFrame 在 commands.Submit 前销毁超宽路径专用页）
    /// 必须把 VkImage/VkDeviceMemory 销毁延后到该录制槽提交并执行完毕之后，不能提前销毁触发 VK_ERROR_DEVICE_LOST。
    /// </summary>
    [VulkanFact]
    public void Disposing_texture_during_active_recording_defers_until_submit_completes()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var dst = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            var srcData = new byte[64 * 64 * 4];
            for (int i = 0; i < srcData.Length; i += 4)
            {
                srcData[i] = 17;
                srcData[i + 1] = 200;
                srcData[i + 2] = 99;
                srcData[i + 3] = 255;
            }

            for (int frame = 0; frame < 8; frame++)
            {
                using var cl = Device.BeginCommands();
                var transient = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
                cl.UploadTexture(transient, new PixelRect(0, 0, 64, 64), srcData, 64 * 4);
                cl.CopyTexture(transient, new PixelRect(0, 0, 64, 64), dst, 0, 0);
                // 关键：在 Submit() 之前释放（且上一帧已完成），复现 MaskAtlas.EndFrame() 的调用时序
                transient.Dispose();
                var sub = cl.Submit();
                sub.Wait();
            }

            var actual = new byte[4];
            using (var cl = Device.BeginCommands())
            {
                using var rb = cl.ReadTexture(dst, new PixelRect(0, 0, 1, 1));
                cl.Submit().Wait();
                rb.CopyTo(actual, 4);
            }
            Assert.Equal((byte)17, actual[0]);
            Assert.Equal((byte)200, actual[1]);
            Assert.Equal((byte)99, actual[2]);
            Assert.Equal((byte)255, actual[3]);
        }
    }
}
