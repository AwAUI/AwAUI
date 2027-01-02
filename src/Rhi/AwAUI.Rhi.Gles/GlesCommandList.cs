using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 一个 EGL/GLES 命令列表。GL 是立即模式：录制时命令立刻进入上下文的命令流，<see cref="Submit"/> 只做
/// 交换链上屏、<c>glFlush</c> 与 fence 登记。因此「未提交就释放」无法撤回已经发出的绘制（Metal 可以丢弃命令缓冲）；
/// 调用方总是整帧重画，丢弃的绘制只会留下本帧的部分内容，下一帧会被覆盖。
/// <para>上传数据先写入 CPU 暂存区，第一次 <see cref="GpuRenderPass.SetBuffer"/> 时按需写入 GL 缓冲。</para>
/// </summary>
internal sealed class GlesCommandList : GpuCommandList
{
    readonly GlesDevice? _device;
    readonly Interop.GlesApi _gl;
    readonly int _program;
    readonly int _perspectiveProgram;
    readonly int _uniformBuffer;
    readonly int _uniformBufferAlignment;
    readonly int _uniformBufferCapacity;
    readonly int _samplerNearest;
    readonly int _samplerLinear;
    readonly int _clipPlaceholderTexture;
    readonly bool _ownedByDevice;
    readonly GlesUploadBuffer _buffer = new();
    byte[] _staging = Array.Empty<byte>();
    int _staged;
    int _uploaded;
    int _glBuffer;
    int _glCapacity;
    int _streamBase;
    int _streamTail;
    int _vertexArray;
    int _perspectiveVertexArray;
    int _triangleMeshVertexArray;
    int _clipTexture;
    int _clipTextureHeight;
    byte[]? _windowClipBytes;
    int _validClipBytes;
    int _uniformBufferOffset;
    GpuBufferRange _instanceRange;
    GlesRenderPass? _pass;
    GlesSwapchain? _present;
    bool _currentTargetIsDefaultFramebuffer;
    bool _androidWindowPass;
    Vector4? _windowClear;
    Vector4 _uniformTarget;
    bool _done;

    // GL 状态镜像缓存（在 BeginFrame / PassEnded / ReleaseGlObjects 时失效）
    int _lastAttribBuffer;
    int _lastAttribOffset = -1;
    int _lastPerspectiveAttribBuffer;
    int _lastPerspectiveAttribOffset = -1;
    int _lastTriangleAttribBuffer;
    int _lastTriangleAttribOffset = -1;
    int _boundVao;
    int _boundProgram;
    GpuPipelineKind _boundPipelineKind;
    bool _hasBlendState;
    GpuBlendState _boundBlendState;
    int _boundClipTexture;
    uint _activeTextureUnit;

    public GlesCommandList(GlesDevice device, bool ownedByDevice = false)
    {
        _device = device;
        _gl = device.Gl;
        _program = 0;
        _perspectiveProgram = 0;
        _uniformBuffer = device.UniformBuffer;
        _uniformBufferAlignment = device.UniformBufferAlignment;
        _uniformBufferCapacity = device.UniformBufferCapacity;
        _samplerNearest = device.Sampler(GpuSamplerFilter.Nearest);
        _samplerLinear = device.Sampler(GpuSamplerFilter.Linear);
        _clipPlaceholderTexture = device.ClipPlaceholderTexture;
        _ownedByDevice = ownedByDevice;
    }

    internal GlesCommandList(
        Interop.GlesApi gl,
        int program,
        int uniformBuffer,
        int samplerNearest,
        int samplerLinear,
        int clipPlaceholderTexture,
        bool ownedByDevice = false,
        int perspectiveProgram = 0)
    {
        _device = null;
        _gl = gl;
        _program = program;
        _perspectiveProgram = perspectiveProgram != 0 ? perspectiveProgram : program;
        _uniformBuffer = uniformBuffer;
        _uniformBufferAlignment = 256;
        _uniformBufferCapacity = GlesDevice.UniformBufferSize;
        _samplerNearest = samplerNearest;
        _samplerLinear = samplerLinear;
        _clipPlaceholderTexture = clipPlaceholderTexture;
        _ownedByDevice = ownedByDevice;
    }

    internal bool IsDone => _done;

    /// <summary>复用命令列表开始新一帧：重置上传游标与状态缓存，保留已创建的 VAO / VBO / 裁剪纹理与暂存区。</summary>
    internal void BeginFrame()
    {
        _staged = 0;
        _uploaded = 0;
        _instanceRange = default;
        _pass = null;
        _present = null;
        _currentTargetIsDefaultFramebuffer = false;
        _androidWindowPass = false;
        _windowClear = null;
        _done = false;
        InvalidateStateCache();
    }

    void InvalidateStateCache()
    {
        _lastAttribBuffer = 0;
        _lastAttribOffset = -1;
        _lastPerspectiveAttribBuffer = 0;
        _lastPerspectiveAttribOffset = -1;
        _lastTriangleAttribBuffer = 0;
        _lastTriangleAttribOffset = -1;
        _boundVao = 0;
        _boundProgram = 0;
        _boundPipelineKind = GpuPipelineKind.Quad;
        _hasBlendState = false;
        _boundClipTexture = 0;
        _activeTextureUnit = 0;
    }

    public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
    {
        ThrowIfDone();
        if (alignment < 16 || (alignment & (alignment - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a power of two of at least 16.");
        int offset = AlignUp(_staged, alignment);
        EnsureStaging(offset + data.Length);
        data.CopyTo(new Span<byte>(_staging, offset, data.Length));
        _staged = offset + data.Length;
        return new GpuBufferRange(_buffer, offset, data.Length);
    }

    static int AlignUp(int value, int alignment) => (int)(((long)value + alignment - 1) & ~(long)(alignment - 1));

    void EnsureStaging(int needed)
    {
        if (needed <= _staging.Length) return;
        int size = Math.Max(Math.Max(needed, 4096), _staging.Length * 2);
        Array.Resize(ref _staging, size);
    }

    public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        ThrowIfDone();
        ThrowIfInPass();
        if (texture is not GlesTexture target) throw new ArgumentException("The texture belongs to a different device.", nameof(texture));
        if (region.IsEmpty) return;
        if (region.X < 0 || region.Y < 0 || region.Right > target.Width || region.Bottom > target.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        int bpp = GpuTexture.BytesPerPixel(target.Format);
        int tight = region.Width * bpp;
        if (rowBytes < tight) throw new ArgumentOutOfRangeException(nameof(rowBytes));
        long needed = (long)rowBytes * (region.Height - 1) + tight;
        if (data.Length < needed) throw new ArgumentException("Not enough pixel data for the region.", nameof(data));

        var storage = GlesFormats.Storage(target.Format);
        uint uploadFormat = GlesFormats.UploadFormat(target.Format);
        bool swapBgra = GlesFormats.RequiresBgraToRgbaSwap(target.Format);

        SetActiveTexture(GL_TEXTURE0);
        _gl.BindTexture(GL_TEXTURE_2D, target.Handle);
        _gl.PixelStorei(GL_UNPACK_ALIGNMENT, 1);
        try
        {
            if (swapBgra)
            {
                // 逐行交换 R/B 后按紧密行距上传（从 ArrayPool 租用零堆分配）
                byte[] temp = ArrayPool<byte>.Shared.Rent(tight * region.Height);
                try
                {
                    for (int y = 0; y < region.Height; y++)
                    {
                        GlesFormats.SwapRedBlue(
                            data.Slice(y * rowBytes, tight),
                            new Span<byte>(temp, y * tight, tight));
                    }
                    _gl.PixelStorei(GL_UNPACK_ROW_LENGTH, 0);
                    fixed (byte* p = temp)
                        unsafe { _gl.TexSubImage2D(GL_TEXTURE_2D, 0, region.X, region.Y, region.Width, region.Height, uploadFormat, storage.Type, (IntPtr)p); }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(temp);
                }
            }
            else if (rowBytes % bpp == 0)
            {
                // GL_UNPACK_ROW_LENGTH 以像素计；行距不是 bpp 的整数倍时只能重排
                _gl.PixelStorei(GL_UNPACK_ROW_LENGTH, rowBytes / bpp);
                fixed (byte* p = data)
                    unsafe { _gl.TexSubImage2D(GL_TEXTURE_2D, 0, region.X, region.Y, region.Width, region.Height, uploadFormat, storage.Type, (IntPtr)p); }
            }
            else
            {
                byte[] temp = ArrayPool<byte>.Shared.Rent(tight * region.Height);
                try
                {
                    for (int y = 0; y < region.Height; y++)
                        data.Slice(y * rowBytes, tight).CopyTo(new Span<byte>(temp, y * tight, tight));
                    _gl.PixelStorei(GL_UNPACK_ROW_LENGTH, 0);
                    fixed (byte* p = temp)
                        unsafe { _gl.TexSubImage2D(GL_TEXTURE_2D, 0, region.X, region.Y, region.Width, region.Height, uploadFormat, storage.Type, (IntPtr)p); }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(temp);
                }
            }
        }
        finally
        {
            _gl.PixelStorei(GL_UNPACK_ROW_LENGTH, 0);
            _gl.PixelStorei(GL_UNPACK_ALIGNMENT, 4);
            _gl.BindTexture(GL_TEXTURE_2D, 0);
        }
    }

    public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
    {
        ThrowIfDone();
        ThrowIfInPass();
        if (source is not GlesTexture src) throw new ArgumentException("The texture belongs to a different device.", nameof(source));
        if (destination is not GlesTexture dst) throw new ArgumentException("The texture belongs to a different device.", nameof(destination));
        if (src.Format != dst.Format) throw new ArgumentException("Texture formats must match.", nameof(destination));
        if (sourceRect.IsEmpty) return;
        if (sourceRect.X < 0 || sourceRect.Y < 0 || sourceRect.Right > src.Width || sourceRect.Bottom > src.Height
            || destinationX < 0 || destinationY < 0
            || destinationX + sourceRect.Width > dst.Width || destinationY + sourceRect.Height > dst.Height)
            throw new ArgumentOutOfRangeException(nameof(sourceRect));

        if (src.IsDefaultFramebuffer || dst.IsDefaultFramebuffer)
        {
            if (src.IsDefaultFramebuffer && src.EglSurface != IntPtr.Zero)
                _device?.MakeWindowCurrent(src.EglSurface);
            else if (dst.IsDefaultFramebuffer && dst.EglSurface != IntPtr.Zero)
                _device?.MakeWindowCurrent(dst.EglSurface);

            // 默认帧缓冲（FBO 0）原点在左下，离屏 FBO 原点在左上；通过 glBlitFramebuffer 完成精确 Y 翻转拷贝，
            // 使 DstCopy（高级混合）与 CopyToLayer（backdrop-filter）在直出模式下输出逐像素一致的顶行优先图像。
            _gl.Disable(GL_SCISSOR_TEST);
            _gl.ColorMask(255, 255, 255, 255);
            // 先取齐两个 FBO 再绑定：EnsureFramebuffer 第一次创建 FBO 时会绑定 GL_FRAMEBUFFER（读、写两个目标）。
            // 夹在两次绑定之间会把「读」也换成目标自己，变成自己拷自己：严格的驱动（Adreno）报 GL_INVALID_OPERATION，
            // 宽松的驱动不报错但拷出空白。
            int readFramebuffer = src.EnsureFramebuffer();
            int drawFramebuffer = dst.EnsureFramebuffer();
            _gl.BindFramebuffer(GL_READ_FRAMEBUFFER, readFramebuffer);
            _gl.BindFramebuffer(GL_DRAW_FRAMEBUFFER, drawFramebuffer);

            int srcX0 = sourceRect.X;
            int srcX1 = sourceRect.Right;
            int srcY0 = src.IsDefaultFramebuffer ? src.Height - sourceRect.Bottom : sourceRect.Y;
            int srcY1 = src.IsDefaultFramebuffer ? src.Height - sourceRect.Y : sourceRect.Bottom;

            int dstX0 = destinationX;
            int dstX1 = destinationX + sourceRect.Width;
            int dstY0, dstY1;
            if (src.IsDefaultFramebuffer == dst.IsDefaultFramebuffer)
            {
                dstY0 = dst.Height - (destinationY + sourceRect.Height);
                dstY1 = dst.Height - destinationY;
            }
            else if (src.IsDefaultFramebuffer)
            {
                // FBO 0 (bottom-up) -> 离屏 FBO (top-down)：在目标端翻转 Y，使逻辑顶部落在 destinationY
                dstY0 = destinationY + sourceRect.Height;
                dstY1 = destinationY;
            }
            else
            {
                // 离屏 FBO (top-down) -> FBO 0 (bottom-up)：逻辑顶部落在 dst.Height - destinationY
                dstY0 = dst.Height - destinationY;
                dstY1 = dst.Height - (destinationY + sourceRect.Height);
            }
            _gl.BlitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1,
                GL_COLOR_BUFFER_BIT, GL_NEAREST);
            _device?.CheckGl("texture copy");
            return;
        }

        // 逻辑行号 == FBO 行号，源 / 目标矩形都直接使用（见 GlesCoordinates）。
        int framebuffer = src.EnsureFramebuffer();
        _gl.BindFramebuffer(GL_READ_FRAMEBUFFER, framebuffer);
        SetActiveTexture(GL_TEXTURE0);
        _gl.BindTexture(GL_TEXTURE_2D, dst.Handle);
        _gl.CopyTexSubImage2D(GL_TEXTURE_2D, 0, destinationX, destinationY,
            sourceRect.X, sourceRect.Y, sourceRect.Width, sourceRect.Height);
        _gl.BindTexture(GL_TEXTURE_2D, 0);
        _device?.CheckGl("texture copy");
    }

    public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect)
    {
        ThrowIfDone();
        ThrowIfInPass();
        if (texture is not GlesTexture target) throw new ArgumentException("The texture belongs to a different device.", nameof(texture));
        rect = GlesCoordinates.Readback(rect, target.Size);
        if (rect.IsEmpty) return new GlesReadback(rect.Size, target.Format, Array.Empty<byte>());

        int bpp = GpuTexture.BytesPerPixel(target.Format);
        int rowBytes = rect.Width * bpp;
        var data = new byte[rowBytes * rect.Height];
        bool isHalfFloat = target.Format == GpuTextureFormat.Rgba16Float;
        var rgba = isHalfFloat ? data : new byte[rect.Width * rect.Height * 4];

        _gl.GetError(); // 清掉与本次读取无关的陈旧错误
        if (target.IsDefaultFramebuffer && target.EglSurface != IntPtr.Zero)
            _device?.MakeWindowCurrent(target.EglSurface);
        int framebuffer = target.EnsureFramebuffer();
        int readY = target.IsDefaultFramebuffer ? target.Height - rect.Bottom : rect.Y;
        _gl.BindFramebuffer(GL_READ_FRAMEBUFFER, framebuffer);
        _gl.PixelStorei(GL_PACK_ALIGNMENT, 1);
        _gl.PixelStorei(GL_PACK_ROW_LENGTH, 0);
        try
        {
            uint readType = isHalfFloat ? GL_HALF_FLOAT : GL_UNSIGNED_BYTE;
            fixed (byte* p = rgba)
                unsafe { _gl.ReadPixels(rect.X, readY, rect.Width, rect.Height, GL_RGBA, readType, (IntPtr)p); }

            uint error = _gl.GetError();
            if (error == GL_CONTEXT_LOST)
            {
                _device?.MarkLost();
                throw new GpuException("The OpenGL ES context was lost during texture readback.");
            }
            if (error != GL_NO_ERROR)
            {
                // 有的实现只接受 GL_IMPLEMENTATION_COLOR_READ_FORMAT。BGRA 时重读一次并交换 R/B。
                _gl.GetIntegerv(GL_IMPLEMENTATION_COLOR_READ_FORMAT, out int implementationFormat);
                if (!isHalfFloat && implementationFormat == (int)GL_BGRA_EXT)
                {
                    fixed (byte* p = rgba)
                        unsafe { _gl.ReadPixels(rect.X, readY, rect.Width, rect.Height, GL_BGRA_EXT, GL_UNSIGNED_BYTE, (IntPtr)p); }
                    uint retry = _gl.GetError();
                    if (retry != GL_NO_ERROR) throw new GpuException($"glReadPixels failed (0x{retry:X4}).");
                    for (int i = 0; i + 3 < rgba.Length; i += 4)
                        (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
                }
                else
                {
                    throw new GpuException($"glReadPixels failed (0x{error:X4}; implementation format 0x{implementationFormat:X4}).");
                }
            }

            if (!isHalfFloat)
            {
                for (int y = 0; y < rect.Height; y++)
                {
                    int srcRow = target.IsDefaultFramebuffer ? rect.Height - 1 - y : y;
                    GlesFormats.ConvertReadbackRow(
                        new ReadOnlySpan<byte>(rgba, srcRow * rect.Width * 4, rect.Width * 4),
                        new Span<byte>(data, y * rowBytes, rowBytes),
                        rect.Width, target.Format);
                }
            }
            else if (target.IsDefaultFramebuffer && rect.Height > 1)
            {
                byte[] rowTemp = ArrayPool<byte>.Shared.Rent(rowBytes);
                try
                {
                    for (int y = 0; y < rect.Height / 2; y++)
                    {
                        int opp = rect.Height - 1 - y;
                        Buffer.BlockCopy(data, y * rowBytes, rowTemp, 0, rowBytes);
                        Buffer.BlockCopy(data, opp * rowBytes, data, y * rowBytes, rowBytes);
                        Buffer.BlockCopy(rowTemp, 0, data, opp * rowBytes, rowBytes);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rowTemp);
                }
            }
        }
        finally
        {
            _gl.PixelStorei(GL_PACK_ALIGNMENT, 4);
        }
        return new GlesReadback(rect.Size, target.Format, data);
    }

    public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
    {
        ThrowIfDone();
        ThrowIfInPass();
        if (desc.Target is not GlesTexture target) throw new ArgumentException("The texture belongs to a different device.", nameof(desc));
        if ((target.Usage & GpuTextureUsage.RenderTarget) == 0)
            throw new ArgumentException("The texture is not a render target.", nameof(desc));

        if (target.IsDefaultFramebuffer && target.EglSurface != IntPtr.Zero)
            _device?.MakeWindowCurrent(target.EglSurface);

        int framebuffer = target.EnsureFramebuffer();
        _gl.BindFramebuffer(GL_FRAMEBUFFER, framebuffer);
        _gl.Viewport(0, 0, target.Width, target.Height);
        _gl.Enable(GL_SCISSOR_TEST);
        _gl.Scissor(0, 0, target.Width, target.Height);
        _gl.Disable(GL_DEPTH_TEST);
        _gl.Disable(GL_CULL_FACE);
        _gl.Disable(GL_STENCIL_TEST);
        _gl.Disable(GL_DITHER);
        _gl.ColorMask(255, 255, 255, 255);

        _androidWindowPass = target.IsAndroidWindow;
        _windowClear = null;
        _uniformTarget = default;
        if (desc.Load == GpuLoadAction.Clear)
        {
            // Clear 用预乘色
            float a = Clamp01(desc.ClearColor.A);
            float r = Clamp01(desc.ClearColor.R) * a;
            float g = Clamp01(desc.ClearColor.G) * a;
            float b = Clamp01(desc.ClearColor.B) * a;
            // Android 直出时等首批实例就绪后再清屏，把不透明整屏背景合进同一次 clear。
            if (_androidWindowPass) _windowClear = new(r, g, b, a);
            else
            {
                _gl.ClearColor(r, g, b, a);
                _gl.Clear(GL_COLOR_BUFFER_BIT);
            }
        }
        else if (desc.Load == GpuLoadAction.DontCare)
        {
            // TBDR 移动端 GPU 上用 glInvalidateFramebuffer 告知瓦片引擎丢弃旧内容，避免昂贵的瓦片 DRAM 加载与冗余清屏写回
            if (_gl.HasInvalidateFramebuffer)
                _gl.InvalidateFramebuffer(GL_FRAMEBUFFER, target.IsDefaultFramebuffer ? GL_COLOR : GL_COLOR_ATTACHMENT0);
            else
            {
                _gl.ClearColor(0f, 0f, 0f, 0f);
                _gl.Clear(GL_COLOR_BUFFER_BIT);
            }
        }

        _currentTargetIsDefaultFramebuffer = target.IsDefaultFramebuffer;
        _instanceRange = default;
        _pass = new GlesRenderPass(this, target);
        return _pass;
    }

    static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    // 清屏必须早于第一条绘制、更改 scissor 或结束空通道，且不能在 Load 通道触发。
    internal void FlushWindowClear()
    {
        if (_windowClear is not { } c) return;
        _windowClear = null;
        _gl.ClearColor(c.X, c.Y, c.Z, c.W);
        _gl.Clear(GL_COLOR_BUFFER_BIT);
    }

    internal void PassEnded(GlesRenderPass pass)
    {
        if (!ReferenceEquals(_pass, pass)) return;
        FlushWindowClear();
        _pass = null;
        _androidWindowPass = false;
        _currentTargetIsDefaultFramebuffer = false;
        InvalidateStateCache();
    }

    public override void Present(GpuSwapchain swapchain)
    {
        ThrowIfDone();
        if (swapchain is not GlesSwapchain gles) throw new ArgumentException("The swapchain belongs to a different device.", nameof(swapchain));
        _present = gles;
    }

    public override GpuSubmission Submit()
    {
        ThrowIfDone();
        if (_pass is not null)
        {
            _pass.End();
            _pass = null;
        }
        var window = _present is { } swapchain && PreparePresentation(swapchain) ? swapchain : null;
        // fence 必须覆盖最后一次 blit / 读回，但要赶在 swap 的隐式 flush 之前。
        // 否则它单独留在下一批命令里，下一帧查询时可能还没送到 GPU。
        bool paced = window?.IsPacedAndroidWindow == true;
        var sync = paced ? _device!.WindowSync : null;
        // 同一设备、同一同步窗口连续提交时，让后一帧的 fence 覆盖同一 GL 流中的两帧。
        // 首帧、跨窗口、非复用命令列表仍独立提交。每帧照常 swap，仍占一个在途槽。
        IntPtr surface = _ownedByDevice && sync is { BatchEnabled: true } ? window!.EglSurface : IntPtr.Zero;
        var previous = surface != IntPtr.Zero ? _device!.PreviousWindowFrame(surface) : null;
        bool defer = previous is { NeedsFence: false } && sync is { CanBatch: true };
        IntPtr fence = defer ? IntPtr.Zero : sync?.TryCreate(_device) ?? IntPtr.Zero;
        if (!defer && fence == IntPtr.Zero)
        {
            sync = null;
            fence = _gl.FenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
        }
        if (!defer && fence == IntPtr.Zero)
        {
            _device?.CheckGl("glFenceSync");
            throw new GpuException("glFenceSync failed.");
        }
        try
        {
            if (window is not null) _device!.SwapBuffers(window.EglSurface);
            else _gl.Flush();
        }
        catch
        {
            // swap 失败会走重建表面 / 设备丢失路径；此时 fence 尚未交给设备队列。
            if (fence != IntPtr.Zero && _device is not { Disposed: true })
            {
                if (sync is not null) sync.Destroy(fence);
                else if (_device is not { IsLost: true }) _gl.DeleteSync(fence);
            }
            throw;
        }
        _done = true;
        if (_ownedByDevice)
            InvalidateStateCache();
        else
            ReleaseGlObjects();
        // 必须在 swap 成功后才能转交句柄。失败时上一帧仍可独立补 fence。
        var submission = previous is not null && previous.TrySeal(fence, sync)
            ? previous : new GlesSubmission(_device, _gl, fence, paced, defer ? null : sync, surface);
        _device?.Track(submission);
        return submission;
    }

    /// <summary>准备窗口默认帧缓冲。直出模式无需 blit；返回 true 时由提交路径执行一次 swap。</summary>
    bool PreparePresentation(GlesSwapchain swapchain)
    {
        var texture = swapchain.CurrentTexture;
        if (texture is null || !swapchain.IsValid) return false;

        _device!.MakeWindowCurrent(swapchain.EglSurface);
        if (texture.IsDefaultFramebuffer)
        {
            var fullRect = new PixelRect(0, 0, texture.Width, texture.Height);
            swapchain.RecordPresentation(GlesPresentationInfo.Direct(texture.Size, swapchain.CachedEglSurfaceSize, fullRect));
            if (swapchain.CapturePresentedFrames)
                swapchain.SetCapture(ReadDefaultFramebuffer(fullRect));
            swapchain.ApplySwapInterval();
            return true;
        }

        var surfaceSize = !swapchain.CachedEglSurfaceSize.IsEmpty
            ? swapchain.CachedEglSurfaceSize
            : (swapchain.TryQueryEglSurfaceSize(out var queriedSize) ? queriedSize : texture.Size);
        var info = BlitTextureToDefaultFramebuffer(
            texture,
            surfaceSize,
            swapchain.PresentationRegion,
            swapchain.CapturePresentedFrames,
            out var captured);
        swapchain.RecordPresentation(in info);
        if (captured is not null)
            swapchain.SetCapture(captured);
        swapchain.ApplySwapInterval();
        return true;
    }

    /// <summary>
    /// 把离屏交换链纹理 1:1 blit 到默认帧缓冲（FBO 0）的有效呈现区域，并按需读回该区域的已呈现像素。
    /// </summary>
    internal GlesPresentationInfo BlitTextureToDefaultFramebuffer(
        GlesTexture texture,
        PixelSize surfaceSize,
        SurfacePresentationRegion? hostRegion,
        bool capture,
        out GpuReadback? captured) =>
        BlitFramebufferToDefaultFramebuffer(
            texture.EnsureFramebuffer(),
            texture.Size,
            surfaceSize,
            hostRegion,
            capture,
            out captured);

    /// <summary>
    /// 拆为内部方法供无硬件 EGL 环境的单元测试直接校验 <c>glClear</c> / <c>glBlitFramebuffer</c> / <c>glReadPixels</c> 坐标。
    /// </summary>
    internal GlesPresentationInfo BlitFramebufferToDefaultFramebuffer(
        int readFramebuffer,
        PixelSize textureSize,
        PixelSize surfaceSize,
        SurfacePresentationRegion? hostRegion,
        bool capture,
        out GpuReadback? captured)
    {
        captured = null;
        _gl.Disable(GL_SCISSOR_TEST);
        _gl.ColorMask(255, 255, 255, 255);
        _gl.BindFramebuffer(GL_READ_FRAMEBUFFER, readFramebuffer);
        _gl.BindFramebuffer(GL_DRAW_FRAMEBUFFER, 0);

        var presentationRect = GlesCoordinates.ResolvePresentationRect(textureSize, surfaceSize, hostRegion);
        bool needsClear = surfaceSize.Width != textureSize.Width
            || surfaceSize.Height != textureSize.Height
            || presentationRect.X != 0
            || presentationRect.Y != 0
            || presentationRect.Width != textureSize.Width
            || presentationRect.Height != textureSize.Height;
        if (needsClear)
        {
            // 尺寸过渡或有效呈现区域小于底层表面时，先清空默认帧缓冲再 1:1 blit，避免残留旧帧像素或纵向压扁。
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(GL_COLOR_BUFFER_BIT);
        }

        var (src, dst) = GlesCoordinates.PresentBlitRects(textureSize.Width, textureSize.Height, presentationRect);
        if (src.X1 > src.X0 && src.Y1 > src.Y0)
            _gl.BlitFramebuffer(src.X0, src.Y0, src.X1, src.Y1, dst.X0, dst.Y0, dst.X1, dst.Y1,
                GL_COLOR_BUFFER_BIT, GL_NEAREST);
        // 诊断：读回有效呈现区域内实际送到窗口的像素（blit 之后、swap 之前），这样捕获帧也包含上屏的 y 翻转。
        if (capture && !presentationRect.IsEmpty)
            captured = ReadDefaultFramebuffer(presentationRect);
        _gl.BindFramebuffer(GL_FRAMEBUFFER, 0);
        return GlesPresentationInfo.Blit(textureSize, surfaceSize, presentationRect, src, dst);
    }

    /// <summary>
    /// 读回窗口默认帧缓冲指定区域（左下角原点）的像素（RGBA8）。默认帧缓冲原点在左下，行序要翻转回逻辑像素的从上到下。
    /// 只在 <see cref="GlesSwapchain.CapturePresentedFrames"/> 打开时调用。
    /// </summary>
    GpuReadback ReadDefaultFramebuffer(PixelRect region)
    {
        int width = region.Width;
        int height = region.Height;
        if (width <= 0 || height <= 0)
            return new GlesReadback(default, GpuTextureFormat.Rgba8Unorm, Array.Empty<byte>());
        int rowBytes = width * 4;
        var data = new byte[rowBytes * height];
        var rgba = new byte[rowBytes * height];

        _gl.GetError(); // 清掉与本次读取无关的陈旧错误
        _gl.BindFramebuffer(GL_READ_FRAMEBUFFER, 0);
        _gl.PixelStorei(GL_PACK_ALIGNMENT, 1);
        _gl.PixelStorei(GL_PACK_ROW_LENGTH, 0);
        try
        {
            fixed (byte* p = rgba)
                unsafe { _gl.ReadPixels(region.X, region.Y, width, height, GL_RGBA, GL_UNSIGNED_BYTE, (IntPtr)p); }

            uint error = _gl.GetError();
            if (error == GL_CONTEXT_LOST)
            {
                _device?.MarkLost();
                throw new GpuException("The OpenGL ES context was lost during presented-frame readback.");
            }
            if (error != GL_NO_ERROR)
            {
                _gl.GetIntegerv(GL_IMPLEMENTATION_COLOR_READ_FORMAT, out int implementationFormat);
                if (implementationFormat == (int)GL_BGRA_EXT)
                {
                    fixed (byte* p = rgba)
                        unsafe { _gl.ReadPixels(region.X, region.Y, width, height, GL_BGRA_EXT, GL_UNSIGNED_BYTE, (IntPtr)p); }
                    uint retry = _gl.GetError();
                    if (retry != GL_NO_ERROR) throw new GpuException($"glReadPixels(window) failed (0x{retry:X4}).");
                    for (int i = 0; i + 3 < rgba.Length; i += 4)
                        (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
                }
                else
                {
                    throw new GpuException($"glReadPixels(window) failed (0x{error:X4}; implementation format 0x{implementationFormat:X4}).");
                }
            }

            // GL 第 0 行是有效区域底部；逻辑第 0 行是有效区域顶部
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(rgba, (height - 1 - y) * rowBytes, data, y * rowBytes, rowBytes);
        }
        finally
        {
            _gl.PixelStorei(GL_PACK_ALIGNMENT, 4);
        }
        return new GlesReadback(new PixelSize(width, height), GpuTextureFormat.Rgba8Unorm, data);
    }

    internal void OnInstanceBuffer(in GpuBufferRange range)
    {
        if (range.Buffer is null) throw new ArgumentException("The buffer range has no buffer.", nameof(range));
        if (range.Buffer is not GlesUploadBuffer)
            throw new ArgumentException("The buffer was not created by this command list.", nameof(range));
        SyncStaging();
        _instanceRange = range;
    }

    internal void OnClipBuffer(in GpuBufferRange range)
    {
        if (range.Buffer is null || range.Length < GpuClipShape.SizeInBytes)
        {
            return;   // 没有裁剪形状：绘制时绑定占位纹理
        }
        if (_instanceRange.Buffer == range.Buffer && _instanceRange.Offset == range.Offset && _instanceRange.Length == range.Length)
        {
            // 编码器在没有裁剪形状时把实例缓冲当作占位绑定（着色器不会读取）
            return;
        }
        SyncStaging();
        int count = range.Length / GpuClipShape.SizeInBytes;
        UploadClipShapes(range.Offset, count);
    }

    void UploadClipShapes(int offset, int count)
    {
        if (count <= 0) return;
        // 进度条等局部更新通常只改变实例，外层圆角裁剪不变。重复写同一张仍在被上一帧
        // 采样的纹理会使驱动串行化。暂存区每帧复用，不能只比较 offset 或引用。
        int length = count * GpuClipShape.SizeInBytes;
        bool remember = _androidWindowPass && _ownedByDevice && length <= 4096;
        if (remember && _validClipBytes == length
            && _staging.AsSpan(offset, length).SequenceEqual(_windowClipBytes.AsSpan(0, length)))
            return;

        // 离屏通道也会改写这张私有纹理；只有实际上传成功后才能再次命中。
        _validClipBytes = 0;
        SetActiveTexture(GL_TEXTURE0 + 4u);
        if (_clipTexture == 0)
        {
            _gl.GenTextures(1, out _clipTexture);
            _gl.BindTexture(GL_TEXTURE_2D, _clipTexture);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        }
        else
        {
            _gl.BindTexture(GL_TEXTURE_2D, _clipTexture);
        }
        fixed (byte* p = _staging)
        {
            unsafe
            {
                IntPtr data = (IntPtr)(p + offset);
                if (count != _clipTextureHeight)
                {
                    // 每个 GpuClipShape = 4 个连续的 RGBA32F 纹素；纹理宽 4、高 = 形状数
                    _gl.TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA32F, GlesShaders.ClipShapeTexels, count, 0,
                        GL_RGBA, GL_FLOAT, data);
                    _clipTextureHeight = count;
                }
                else
                {
                    _gl.TexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, GlesShaders.ClipShapeTexels, count,
                        GL_RGBA, GL_FLOAT, data);
                }
            }
        }
        _gl.BindTexture(GL_TEXTURE_2D, 0);
        _boundClipTexture = 0;
        _device?.CheckGl("clip shape upload");
        if (remember)
        {
            if (_windowClipBytes is null || _windowClipBytes.Length < length) _windowClipBytes = new byte[length];
            _staging.AsSpan(offset, length).CopyTo(_windowClipBytes);
            _validClipBytes = length;
        }
    }

    void SyncStaging()
    {
        if (_staged <= _uploaded) return;
        if (_glBuffer == 0)
            _gl.GenBuffers(1, out _glBuffer);
        _gl.BindBuffer(GL_ARRAY_BUFFER, _glBuffer);
        // Android 直出：在同一块存储中依次追加小帧，永不覆盖仍在使用的区间。
        // 只有页尾不足时才 orphan；同一帧中途扩容时从 CPU 暂存区重新上传整个前缀。
        // 计数器使用小页，密集文字列表单帧常超过 64 KiB。最多保留 512 KiB，
        // 超过半页的大帧以及非窗口路径仍按帧 orphan，避免建立无界上传环。
        const int smallPage = 128 * 1024;
        const int largePage = 512 * 1024;
        bool stream = _androidWindowPass && _ownedByDevice && _staged <= largePage / 2;
        if (_uploaded == 0) _streamBase = stream ? _streamTail : 0;
        if (_staged > _glCapacity - _streamBase || (_uploaded == 0 && _streamBase == 0))
        {
            int capacity = stream
                ? (_staged <= smallPage / 2 ? smallPage : largePage)
                : Math.Max(_staged, Math.Max(4096, _glCapacity));
            unsafe { _gl.BufferData(GL_ARRAY_BUFFER, (IntPtr)capacity, IntPtr.Zero, GL_STREAM_DRAW); }
            _glCapacity = capacity;
            _streamBase = _streamTail = _uploaded = 0;
            _lastAttribBuffer = _lastPerspectiveAttribBuffer = _lastTriangleAttribBuffer = 0;
        }
        fixed (byte* p = _staging)
            unsafe { _gl.BufferSubData(GL_ARRAY_BUFFER, (IntPtr)(_streamBase + _uploaded), (IntPtr)(_staged - _uploaded), (IntPtr)(p + _uploaded)); }
        _streamTail = stream ? AlignUp(_streamBase + _staged, 256) : 0;
        _uploaded = _staged;
    }

    internal void BindInstanceAttributes(int firstInstance)
    {
        if (_instanceRange.Buffer is null || _glBuffer == 0)
            throw new InvalidOperationException("Bind the instance buffer (slot 0) before drawing.");
        if (_boundPipelineKind == GpuPipelineKind.PerspectiveQuad)
        {
            EnsurePerspectiveVertexArray();
            if (_boundVao != _perspectiveVertexArray)
            {
                _gl.BindVertexArray(_perspectiveVertexArray);
                _boundVao = _perspectiveVertexArray;
            }
            int pOffset = GlesCoordinates.FirstInstanceByteOffset(_streamBase + _instanceRange.Offset, firstInstance, GlesShaders.PerspectiveInstanceStride);
            if (_lastPerspectiveAttribBuffer != _glBuffer || _lastPerspectiveAttribOffset != pOffset)
            {
                _gl.BindBuffer(GL_ARRAY_BUFFER, _glBuffer);
                int stride = GlesShaders.PerspectiveInstanceStride;
                unsafe
                {
                    for (uint location = 0; location < GlesShaders.PerspectiveInstanceAttributeCount; location++)
                        _gl.VertexAttribPointer(location, 4, GL_FLOAT, 0, stride, (IntPtr)(pOffset + (int)location * 16));
                }
                _lastPerspectiveAttribBuffer = _glBuffer;
                _lastPerspectiveAttribOffset = pOffset;
            }
            return;
        }
        if (_boundPipelineKind == GpuPipelineKind.TriangleMesh)
        {
            EnsureTriangleMeshVertexArray();
            if (_boundVao != _triangleMeshVertexArray)
            {
                _gl.BindVertexArray(_triangleMeshVertexArray);
                _boundVao = _triangleMeshVertexArray;
            }
            int tOffset = GlesCoordinates.FirstInstanceByteOffset(_streamBase + _instanceRange.Offset, firstInstance, GlesShaders.TriangleMeshInstanceStride);
            if (_lastTriangleAttribBuffer != _glBuffer || _lastTriangleAttribOffset != tOffset)
            {
                _gl.BindBuffer(GL_ARRAY_BUFFER, _glBuffer);
                int stride = GlesShaders.TriangleMeshInstanceStride;
                unsafe
                {
                    for (uint location = 0; location < GlesShaders.TriangleMeshInstanceAttributeCount; location++)
                        _gl.VertexAttribPointer(location, 4, GL_FLOAT, 0, stride, (IntPtr)(tOffset + (int)location * 16));
                }
                _lastTriangleAttribBuffer = _glBuffer;
                _lastTriangleAttribOffset = tOffset;
            }
            return;
        }
        EnsureVertexArray();
        if (_boundVao != _vertexArray)
        {
            _gl.BindVertexArray(_vertexArray);
            _boundVao = _vertexArray;
        }
        int offset = GlesCoordinates.FirstInstanceByteOffset(_streamBase + _instanceRange.Offset, firstInstance);
        if (_lastAttribBuffer != _glBuffer || _lastAttribOffset != offset)
        {
            _gl.BindBuffer(GL_ARRAY_BUFFER, _glBuffer);
            int stride = GlesShaders.InstanceStride;
            unsafe
            {
                for (uint location = 0; location < 10; location++)
                    _gl.VertexAttribPointer(location, 4, GL_FLOAT, 0, stride, (IntPtr)(offset + (int)location * 16));
                // 第 11 个属性是 uint4 Kinds，必须用整型属性指针
                _gl.VertexAttribIPointer(10u, 4, GL_UNSIGNED_INT, stride, (IntPtr)(offset + 160));
            }
            _lastAttribBuffer = _glBuffer;
            _lastAttribOffset = offset;
        }
    }

    void EnsureVertexArray()
    {
        if (_vertexArray != 0) return;
        _gl.GenVertexArrays(1, out _vertexArray);
        _gl.BindVertexArray(_vertexArray);
        _boundVao = _vertexArray;
        for (uint location = 0; location < GlesShaders.InstanceAttributeCount; location++)
        {
            _gl.EnableVertexAttribArray(location);
            _gl.VertexAttribDivisor(location, 1);
        }
        _lastAttribBuffer = 0;
        _lastAttribOffset = -1;
    }

    void EnsurePerspectiveVertexArray()
    {
        if (_perspectiveVertexArray != 0) return;
        _gl.GenVertexArrays(1, out _perspectiveVertexArray);
        _gl.BindVertexArray(_perspectiveVertexArray);
        _boundVao = _perspectiveVertexArray;
        for (uint location = 0; location < GlesShaders.PerspectiveInstanceAttributeCount; location++)
        {
            _gl.EnableVertexAttribArray(location);
            _gl.VertexAttribDivisor(location, 1);
        }
        _lastPerspectiveAttribBuffer = 0;
        _lastPerspectiveAttribOffset = -1;
        _lastTriangleAttribBuffer = 0;
        _lastTriangleAttribOffset = -1;
    }

    void EnsureTriangleMeshVertexArray()
    {
        if (_triangleMeshVertexArray != 0) return;
        _gl.GenVertexArrays(1, out _triangleMeshVertexArray);
        _gl.BindVertexArray(_triangleMeshVertexArray);
        _boundVao = _triangleMeshVertexArray;
        for (uint location = 0; location < GlesShaders.TriangleMeshInstanceAttributeCount; location++)
        {
            _gl.EnableVertexAttribArray(location);
            _gl.VertexAttribDivisor(location, 1);
        }
        _lastTriangleAttribBuffer = 0;
        _lastTriangleAttribOffset = -1;
    }

    internal void SetActiveTexture(uint unit)
    {
        if (_activeTextureUnit == unit) return;
        _gl.ActiveTexture(unit);
        _activeTextureUnit = unit;
    }

    internal void BindClipShapeTexture()
    {
        int target = _clipTexture != 0 ? _clipTexture : _clipPlaceholderTexture;
        if (_boundClipTexture == target) return;
        SetActiveTexture(GL_TEXTURE0 + 4u);
        _gl.BindTexture(GL_TEXTURE_2D, target);
        _gl.BindSampler(4, _samplerNearest);
        _boundClipTexture = target;
    }

    internal void Draw(int vertexCount, int instanceCount, int firstInstance)
    {
        if (vertexCount <= 0 || instanceCount <= 0) return;
        if (_androidWindowPass)
        {
            if (_boundPipelineKind == GpuPipelineKind.QuadFast)
            {
                var batch = WindowBatch(vertexCount, firstInstance, instanceCount);
                if (_windowClear.HasValue && _boundBlendState == GpuBlendState.PremultipliedOver && !batch.IsEmpty)
                {
                    int skip = BackgroundPrefix(batch, _pass!.Target.Size, _uniformTarget);
                    if (skip > 0)
                    {
                        _windowClear = batch[skip - 1].Color;
                        firstInstance += skip;
                        instanceCount -= skip;
                        batch = batch[skip..];
                    }
                }
                if (instanceCount != 0)
                    BindProgram(IsSolidWindowBatch(batch) ? GpuPipelineKind.QuadSolid : GpuPipelineKind.QuadFast);
            }
            FlushWindowClear();
            if (instanceCount == 0) return;
        }
        BindInstanceAttributes(firstInstance);
        BindClipShapeTexture();
        _gl.DrawArraysInstanced(GL_TRIANGLE_STRIP, 0, vertexCount, instanceCount);
    }

    ReadOnlySpan<GpuQuadInstance> WindowBatch(int vertexCount, int first, int count)
    {
        if (vertexCount != GpuQuadUniforms.VertexCount || !ReferenceEquals(_instanceRange.Buffer, _buffer)
            || first < 0 || _instanceRange.Offset < 0 || _instanceRange.Length <= 0
            || _instanceRange.Length % GpuQuadInstance.SizeInBytes != 0
            || _instanceRange.Offset > _uploaded - _instanceRange.Length
            || first > _instanceRange.Length / GpuQuadInstance.SizeInBytes - count) return default;
        unsafe
        {
            var bytes = _staging.AsSpan(_instanceRange.Offset, _instanceRange.Length);
            return MemoryMarshal.Cast<byte, GpuQuadInstance>(bytes).Slice(first, count);
        }
    }

    // 仅在标准窗口坐标下折叠连续的、无裁剪且完全不透明的整屏背景。
    // 任意其他内容都终止匹配，不重排绘制。
    internal static int BackgroundPrefix(ReadOnlySpan<GpuQuadInstance> items, PixelSize size, Vector4 target)
    {
        if (target != new Vector4(0, 0, 2f / size.Width, 2f / size.Height)) return 0;
        var full = new Vector4(0, 0, size.Width, size.Height);
        int n = 0;
        foreach (ref readonly var q in items)
        {
            if (q.Kinds.Shape != QuadShape.Rect || q.Kinds.Paint != QuadPaint.Solid || q.Kinds.Blend != 0
                || q.Clip.Z != 0 || q.Clip.W != 0 || q.Color.W != 1 || q.Bounds != full || q.Shape != full) break;
            n++;
        }
        return n;
    }

    internal static bool IsSolidWindowBatch(ReadOnlySpan<GpuQuadInstance> items)
    {
        foreach (ref readonly var q in items)
        {
            if (q.Kinds.Paint != QuadPaint.Solid || q.Kinds.Blend != 0 || q.Clip.Z != 0 || q.Clip.W != 0) return false;
            if (q.Kinds.Shape is QuadShape.Rect or QuadShape.RoundRect or QuadShape.Ring) continue;
            if (q.Kinds.Shape != QuadShape.Mask || q.Texture.Z != 0) return false;
        }
        return !items.IsEmpty;
    }

    internal void SetUniformBytes(ReadOnlySpan<byte> data)
    {
        if (_androidWindowPass)
            unsafe { _uniformTarget = data.Length >= 16 ? MemoryMarshal.Read<Vector4>(data) : default; }
        if (data.IsEmpty) return;

        // 默认帧缓冲（FBO 0）直出时把 u.target.w（偏移 12 的 float）取负，通知顶点/片元着色器做 Y 翻转。
        if (_currentTargetIsDefaultFramebuffer && data.Length >= 16)
        {
            if (data.Length <= 256)
            {
                Span<byte> flipped = stackalloc byte[data.Length];
                data.CopyTo(flipped);
                NegateTargetW(flipped);
                UploadUniformData(flipped);
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(data.Length);
                try
                {
                    var flipped = rented.AsSpan(0, data.Length);
                    data.CopyTo(flipped);
                    NegateTargetW(flipped);
                    UploadUniformData(flipped);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
            return;
        }

        UploadUniformData(data);
    }

    static void NegateTargetW(Span<byte> uniforms)
    {
        int signByteIndex = BitConverter.IsLittleEndian ? 15 : 12;
        uniforms[signByteIndex] ^= 0x80;
    }

    void UploadUniformData(ReadOnlySpan<byte> data)
    {
        if (_gl.HasBindBufferRange && _uniformBufferCapacity >= data.Length)
        {
            int alignedSize = AlignUp(Math.Max(data.Length, 16), _uniformBufferAlignment);
            int offset;
            bool orphan;
            if (_device is not null)
            {
                offset = _device.AdvanceUniformRing(alignedSize, out orphan);
            }
            else
            {
                if (_uniformBufferOffset + alignedSize > _uniformBufferCapacity)
                {
                    orphan = true;
                    offset = 0;
                    _uniformBufferOffset = alignedSize;
                }
                else
                {
                    orphan = false;
                    offset = _uniformBufferOffset;
                    _uniformBufferOffset = offset + alignedSize;
                }
            }

            _gl.BindBuffer(GL_UNIFORM_BUFFER, _uniformBuffer);
            if (orphan)
                unsafe { _gl.BufferData(GL_UNIFORM_BUFFER, (IntPtr)_uniformBufferCapacity, IntPtr.Zero, GL_STREAM_DRAW); }
            fixed (byte* p = data)
                unsafe { _gl.BufferSubData(GL_UNIFORM_BUFFER, (IntPtr)offset, (IntPtr)data.Length, (IntPtr)p); }
            _gl.BindBufferRange(GL_UNIFORM_BUFFER, 0, _uniformBuffer, (IntPtr)offset, (IntPtr)data.Length);
            return;
        }

        _gl.BindBuffer(GL_UNIFORM_BUFFER, _uniformBuffer);
        fixed (byte* p = data)
            unsafe { _gl.BufferSubData(GL_UNIFORM_BUFFER, IntPtr.Zero, (IntPtr)data.Length, (IntPtr)p); }
    }

    internal void UsePipeline(GpuBlendState blend) => UsePipeline(GpuPipelineKind.Quad, blend);

    void BindProgram(GpuPipelineKind kind)
    {
        int program;
        if (_device is not null)
        {
            program = _device.GetOrCreateProgram(kind, out bool justBound);
            if (justBound)
                _boundProgram = program;
        }
        else
        {
            program = kind == GpuPipelineKind.PerspectiveQuad ? _perspectiveProgram : _program;
        }
        if (_boundProgram != program)
        {
            _gl.UseProgram(program);
            _boundProgram = program;
        }
    }

    internal void UsePipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        _boundPipelineKind = kind;
        // Android 直出窗口直到 Draw 才知道实例区间；只绑定最终选中的程序。
        if (!_androidWindowPass || kind != GpuPipelineKind.QuadFast) BindProgram(kind);
        if (!_hasBlendState || _boundBlendState != blend)
        {
            var state = GlesFormats.Blend(blend);
            if (state.Enabled)
            {
                _gl.Enable(GL_BLEND);
                _gl.BlendEquation(state.Equation);
                _gl.BlendFuncSeparate(state.SourceRgb, state.DestinationRgb, state.SourceAlpha, state.DestinationAlpha);
            }
            else
            {
                _gl.Disable(GL_BLEND);
            }
            _hasBlendState = true;
            _boundBlendState = blend;
        }
    }

    internal void TrimStagingBuffer()
    {
        if (!_done) return;
        _staging = Array.Empty<byte>();
        _staged = 0;
        _uploaded = 0;
        // VAO 也持有 VBO 引用，先断开引用才能真正释放显存。
        if (_glCapacity > 64 * 1024) ReleaseVertexObjects();
        ReleaseClipTexture();
        InvalidateStateCache();
    }

    void ReleaseClipTexture()
    {
        _windowClipBytes = null;
        _validClipBytes = 0;
        if (_clipTexture != 0)
        {
            int texture = _clipTexture;
            _gl.DeleteTextures(1, ref texture);
            _clipTexture = 0;
            _clipTextureHeight = 0;
        }
    }

    internal Interop.GlesApi Gl => _gl;

    internal int DeviceSampler(GpuSamplerFilter filter) =>
        filter == GpuSamplerFilter.Linear ? _samplerLinear : _samplerNearest;

    void ReleaseVertexObjects()
    {
        if (_vertexArray != 0)
        {
            int vao = _vertexArray;
            _gl.DeleteVertexArrays(1, ref vao);
            _vertexArray = 0;
        }
        if (_perspectiveVertexArray != 0)
        {
            int vao = _perspectiveVertexArray;
            _gl.DeleteVertexArrays(1, ref vao);
            _perspectiveVertexArray = 0;
        }
        if (_triangleMeshVertexArray != 0)
        {
            int vao = _triangleMeshVertexArray;
            _gl.DeleteVertexArrays(1, ref vao);
            _triangleMeshVertexArray = 0;
        }
        if (_glBuffer == 0) return;
        _gl.DeleteBuffers(1, ref _glBuffer);
        _glBuffer = _glCapacity = _streamBase = _streamTail = 0;
    }

    internal void ReleaseGlObjects()
    {
        ReleaseVertexObjects();
        ReleaseClipTexture();
        _uploaded = 0;
        InvalidateStateCache();
    }

    void ThrowIfDone()
    {
        if (_done) throw new InvalidOperationException("The command list has already been submitted or disposed.");
    }

    void ThrowIfInPass()
    {
        if (_pass is not null) throw new InvalidOperationException("This operation is not allowed while a render pass is open.");
    }

    public override void Dispose()
    {
        if (_done) return;
        _done = true;
        _pass = null;
        _currentTargetIsDefaultFramebuffer = false;
        _androidWindowPass = false;
        _windowClear = null;
        // 立即模式：已录制的 GL 命令无法撤回；非设备池化列表释放上传资源，池化列表保留待下一帧 orphan 复用
        if (_ownedByDevice)
            InvalidateStateCache();
        else
            ReleaseGlObjects();
    }
}

/// <summary>渲染通道中的绘制命令。状态直接施加到当前上下文，命令按调用顺序进入 GL 命令流。</summary>
internal sealed class GlesRenderPass : GpuRenderPass
{
    readonly GlesCommandList _owner;
    readonly GlesTexture _target;
    bool _ended;

    public GlesRenderPass(GlesCommandList owner, GlesTexture target)
    {
        _owner = owner;
        _target = target;
    }

    public override GpuTexture Target => _target;

    void ThrowIfEnded()
    {
        if (_ended) throw new InvalidOperationException("The render pass has ended.");
    }

    public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        ThrowIfEnded();
        if (kind is not (GpuPipelineKind.Quad or GpuPipelineKind.QuadFast or GpuPipelineKind.QuadSolid or GpuPipelineKind.QuadFilter
            or GpuPipelineKind.QuadGlass or GpuPipelineKind.QuadFramebufferFetch or GpuPipelineKind.PerspectiveQuad
            or GpuPipelineKind.TriangleMesh))
            throw new NotSupportedException($"The GLES backend does not implement the {kind} pipeline.");
        _owner.UsePipeline(kind, blend);
    }

    public override void SetScissor(PixelRect rect)
    {
        ThrowIfEnded();
        _owner.FlushWindowClear();
        rect = GlesCoordinates.Scissor(rect, _target.Size);
        int glY = _target.IsDefaultFramebuffer
            ? (rect.IsEmpty ? 0 : _target.Height - rect.Bottom)
            : rect.Y;
        _owner.Gl.Scissor(rect.X, glY, rect.Width, rect.Height);
    }

    public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
    {
        ThrowIfEnded();
        if (slot < 0 || slot >= 4) throw new ArgumentOutOfRangeException(nameof(slot), "The quad pipeline has texture slots 0..3.");
        if (texture is not GlesTexture gles) throw new ArgumentException("The texture belongs to a different device.", nameof(texture));
        _owner.SetActiveTexture(GL_TEXTURE0 + (uint)slot);
        var gl = _owner.Gl;
        gl.BindTexture(GL_TEXTURE_2D, gles.Handle);
        gl.BindSampler((uint)slot, _owner.DeviceSampler(filter));
    }

    public override void SetBuffer(int slot, in GpuBufferRange range)
    {
        ThrowIfEnded();
        if (slot == GpuQuadUniforms.InstanceSlot)
        {
            _owner.OnInstanceBuffer(range);
            return;
        }
        if (slot == GpuQuadUniforms.ClipShapeSlot)
        {
            _owner.OnClipBuffer(range);
            return;
        }
        throw new NotSupportedException($"The GLES backend does not have a buffer slot {slot}.");
    }

    public override void SetUniforms(int slot, ReadOnlySpan<byte> data)
    {
        ThrowIfEnded();
        if (slot != GpuQuadUniforms.Slot)
            throw new NotSupportedException($"The GLES backend does not have a uniform slot {slot}.");
        if (data.Length > 4096) throw new ArgumentOutOfRangeException(nameof(data), "Uniform data is limited to 4 KB.");
        _owner.SetUniformBytes(data);
    }

    public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
    {
        ThrowIfEnded();
        _owner.Draw(vertexCount, instanceCount, firstInstance);
    }

    public override void End()
    {
        if (_ended) return;
        _ended = true;
        _owner.PassEnded(this);
    }
}

/// <summary>一次提交的完成状态：GL 或 EGL fence。GPU 计时不可用。</summary>
internal sealed class GlesSubmission : GpuSubmission
{
    readonly GlesDevice? _device;
    readonly Interop.GlesApi _gl;
    IntPtr _fence;
    Interop.EglWindowSync? _sync;
    bool _finished;
    GpuException? _failure;

    public GlesSubmission(GlesDevice? device, Interop.GlesApi gl, IntPtr fence, bool pacedAndroidWindow,
        Interop.EglWindowSync? sync = null, IntPtr batchSurface = default)
    {
        _device = device;
        _gl = gl;
        _fence = fence;
        _sync = sync;
        IsPacedAndroidWindow = pacedAndroidWindow;
        BatchSurface = pacedAndroidWindow ? batchSurface : IntPtr.Zero;
    }

    internal bool IsPacedAndroidWindow { get; }
    internal IntPtr BatchSurface { get; private set; }
    internal bool NeedsFence => BatchSurface != IntPtr.Zero && _fence == IntPtr.Zero && !_finished && _failure is null;

    // 仅在第二次提交成功且第一帧未被单独查询时共用完成点；一个句柄只有一个所有者。
    internal bool TrySeal(IntPtr fence, Interop.EglWindowSync? sync)
    {
        if (fence == IntPtr.Zero || !NeedsFence) return false;
        _fence = fence;
        _sync = sync;
        return true;
    }

    public override bool IsCompleted => TryComplete(blocking: false);

    public override TimeSpan? GpuTime => null;

    public override void Wait() => TryComplete(blocking: true);

    bool TryComplete(bool blocking)
    {
        if (_failure is not null) throw _failure;
        if (_finished) return true;
        if (_device is { IsLost: true }) throw new GpuException("The OpenGL ES context was lost.");
        try
        {
            // 窗口停更、切换或第二帧之前调用 Wait / IsCompleted：仍须取得真实的完成信号。
            if (_fence == IntPtr.Zero)
            {
                RecoverFence();
                BatchSurface = IntPtr.Zero;
            }
            uint flags = 0;
            while (true)
            {
                uint status = ClientWait(flags, blocking ? 1_000_000_000UL : 0);
                if (status == GL_ALREADY_SIGNALED || status == GL_CONDITION_SATISFIED)
                {
                    Complete();
                    return true;
                }
                if (status != GL_TIMEOUT_EXPIRED)
                {
                    _device?.CheckGl("glClientWaitSync");
                    throw new GpuException("glClientWaitSync failed.");
                }
                if (!blocking) return false;
                // Submit 已经 flush。只在异常超时后才要求驱动再次 flush。
                flags = GL_SYNC_FLUSH_COMMANDS_BIT;
            }
        }
        catch (GpuException error)
        {
            // 不允许在 EGL 上下文丢失或替换 fence 失败后把空句柄误报为已完成。
            _failure = error;
            throw;
        }
    }

    uint ClientWait(uint flags, ulong timeout)
    {
        if (_sync is null) return _gl.ClientWaitSync(_fence, flags, timeout);
        int status = _sync.Wait(_fence, flags != 0, timeout);
        if (status == Interop.EglWindowSync.EGL_CONDITION_SATISFIED_KHR) return GL_CONDITION_SATISFIED;
        if (status == Interop.EglWindowSync.EGL_TIMEOUT_EXPIRED_KHR) return GL_TIMEOUT_EXPIRED;

        var failed = _sync;
        var handle = _fence;
        _sync = null;
        _fence = IntPtr.Zero;
        failed.Disable(_device, handle);
        RecoverFence();
        return _gl.ClientWaitSync(_fence, 0, timeout);
    }

    // 在同一个上下文补一个覆盖之前全部命令的 GL fence。非阻塞查询仍用零超时。
    void RecoverFence()
    {
        _device?.EnsureCurrentContext();
        _fence = _gl.FenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
        if (_fence == IntPtr.Zero)
        {
            _device?.MarkLost();
            throw new GpuException("Could not recover the window submission fence.");
        }
        _gl.Flush();
    }

    /// <summary>释放 fence；可重复调用。</summary>
    internal void Finish() => Complete();

    void Complete()
    {
        if (_finished) return;
        _finished = true;
        if (_fence != IntPtr.Zero)
        {
            if (_device is not { Disposed: true })
            {
                if (_sync is not null) _sync.Destroy(_fence);
                else if (_device is not { IsLost: true }) _gl.DeleteSync(_fence);
            }
            _fence = IntPtr.Zero;
        }
    }
}

/// <summary>一次纹理回读的结果（CPU 侧紧密缓冲，行序与逻辑像素从上到下一致）。</summary>
internal sealed class GlesReadback : GpuReadback
{
    byte[] _data;

    public GlesReadback(PixelSize size, GpuTextureFormat format, byte[] data) : base(size, format) => _data = data;

    public override void CopyTo(Span<byte> destination, int destinationRowBytes)
    {
        if (Size.IsEmpty) return;
        if (_data.Length == 0) throw new ObjectDisposedException(nameof(GlesReadback));
        int rowBytes = RowBytes;
        if (destinationRowBytes < rowBytes) throw new ArgumentOutOfRangeException(nameof(destinationRowBytes));
        if (destination.Length < (long)destinationRowBytes * (Size.Height - 1) + rowBytes)
            throw new ArgumentException("Destination is too small.", nameof(destination));
        for (int y = 0; y < Size.Height; y++)
            new ReadOnlySpan<byte>(_data, y * rowBytes, rowBytes)
                .CopyTo(destination.Slice(y * destinationRowBytes, rowBytes));
    }

    public override void Dispose() => _data = Array.Empty<byte>();
}
