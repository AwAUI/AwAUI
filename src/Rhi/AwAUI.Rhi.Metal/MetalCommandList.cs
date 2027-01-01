using System;
using System.Collections.Generic;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;
using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal;

/// <summary>
/// 一个 MTLCommandBuffer。上传数据写入设备上传环的共享缓冲块；保序纹理更新编码为 blit，
/// 显式 <see cref="GpuCommandList.UploadTextureImmediate"/> 在统一内存的共享纹理上改用 replaceRegion。
/// 同一时间最多一个打开的编码器：blit 编码器在连续的上传 / 拷贝之间复用，开始渲染通道或提交时结束。
/// </summary>
internal sealed unsafe partial class MetalCommandList : GpuCommandList, ISolidFrameEncoder
{
    readonly MetalDevice _device;
    readonly List<UploadChunk> _chunks = new();
    readonly HashSet<MetalTexture> _gpuUsedTextures = new();
    List<(IntPtr Event, ulong Value)>? _pendingSignalEvents;
    IntPtr _commandBuffer;
    IntPtr _blit;
    IntPtr _renderPassDesc;
    IntPtr _renderPassColor0;
    MetalRenderPass? _pass;
    MetalRenderPass? _reusablePass;
    MetalSwapchain? _present;
    bool _done;
    bool _hasReadback;
    bool _returnedToPool;
    bool _usedPassSampling;

    // Opt-in diagnostics: configure pass descriptors before Metal creates the encoders.
    internal Action<IntPtr, bool>? ConfigurePassSampling { get; set; }

    public MetalCommandList(MetalDevice device)
    {
        _device = device;
        AcquireCommandBuffer();
    }

    void AcquireCommandBuffer()
    {
        using (AutoreleasePool.Push())
            _commandBuffer = Retain(Send(_device.Queue, MetalSelectors.CommandBuffer));
        if (_commandBuffer == IntPtr.Zero) throw new GpuException("Could not create a Metal command buffer.");
    }

    internal void ResetForReuse()
    {
        _gpuUsedTextures.Clear();
        _present = null;
        _done = false;
        _hasReadback = false;
        _returnedToPool = false;
        if (_usedPassSampling)
        {
            ReleaseRenderPassDesc();
            _usedPassSampling = false;
        }
        ConfigurePassSampling = null;
        Submission = null;
        AcquireCommandBuffer();
    }

    internal void ReleasePooledResources()
    {
        ReleaseRenderPassDesc();
    }

    internal void RecordGpuTextureUse(MetalTexture texture) => _gpuUsedTextures.Add(texture);

    public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
    {
        ThrowIfDone();
        if (alignment < 16 || (alignment & (alignment - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(alignment));
        var (chunk, offset) = Allocate(Math.Max(1, data.Length), alignment);
        data.CopyTo(new Span<byte>((byte*)chunk.Contents + offset, data.Length));
        return new GpuBufferRange(chunk.Wrapper, offset, data.Length);
    }

    (UploadChunk Chunk, int Offset) Allocate(int size, int alignment)
    {
        if (_chunks.Count > 0)
        {
            var last = _chunks[_chunks.Count - 1];
            int o = MetalDevice.AlignUp(last.Used, alignment);
            if (o + size <= last.Size)
            {
                last.Used = o + size;
                return (last, o);
            }
        }
        var chunk = _device.RentChunk(size, first: _chunks.Count == 0);
        // 普通用途可以覆盖整个缓冲块，不能让下次常驻行误用已覆盖的地址。
        if (chunk.Rows is { } rows) Array.Clear(rows, 0, rows.Length);
        chunk.Used = size;
        _chunks.Add(chunk);
        return (chunk, 0);
    }

    public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var t = (MetalTexture)texture;
        if (region.IsEmpty) return;
        ValidateTextureUpload(t, region, data, rowBytes, out int bpp, out int tight);
        UploadTextureStaged(t, region, data, rowBytes, bpp, tight);
    }

    public override void UploadTextureImmediate(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var t = (MetalTexture)texture;
        if (region.IsEmpty) return;
        ValidateTextureUpload(t, region, data, rowBytes, out int bpp, out int tight);

        // replaceRegion 返回前已在 CPU 端复制完毕，但不与 GPU 读自动同步：
        // 同一命令列表已有使用、或此前提交仍在 GPU 在途读取同一纹理时，退化为保序 blit（写入上传环由 GPU 按队列顺序拷贝），
        // 避免调用 waitUntilCompleted 阻塞主线程破坏 120Hz 多帧流水线并行；行距不是像素大小的倍数时同样退化为保序 blit。
        if (t.DirectCpuUpload && rowBytes % bpp == 0 && rowBytes < 32767L * bpp
            && !_gpuUsedTextures.Contains(t) && !_device.IsTextureInUse(t))
        {
            fixed (byte* source = data)
                SendReplaceRegion(t.RequireHandle(), MetalSelectors.ReplaceRegion,
                    new MTLRegion(region.X, region.Y, region.Width, region.Height), 0, source, (ulong)rowBytes);
            return;
        }
        UploadTextureStaged(t, region, data, rowBytes, bpp, tight);
    }

    static void ValidateTextureUpload(MetalTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes, out int bpp, out int tight)
    {
        if (region.X < 0 || region.Y < 0
            || (long)region.X + region.Width > texture.Width
            || (long)region.Y + region.Height > texture.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        bpp = GpuTexture.BytesPerPixel(texture.Format);
        tight = region.Width * bpp;
        if (rowBytes < tight) throw new ArgumentOutOfRangeException(nameof(rowBytes));
        long needed = (long)rowBytes * (region.Height - 1) + tight;
        if (data.Length < needed) throw new ArgumentException("Not enough pixel data for the region.", nameof(data));
    }

    void UploadTextureStaged(MetalTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes, int bpp, int tight)
    {
        RecordGpuTextureUse(texture);
        // 按紧密行距复制进上传环（行距对齐到 4 字节）
        int pitch = MetalDevice.AlignUp(tight, 4);
        var (chunk, offset) = Allocate(pitch * region.Height, 256);
        byte* dst = (byte*)chunk.Contents + offset;
        if (rowBytes == tight && pitch == tight)
        {
            int totalBytes = tight * region.Height;
            data.Slice(0, totalBytes).CopyTo(new Span<byte>(dst, totalBytes));
        }
        else
        {
            for (int y = 0; y < region.Height; y++)
                data.Slice(y * rowBytes, tight).CopyTo(new Span<byte>(dst + (long)y * pitch, tight));
        }

        var dstHandle = texture.RequireHandle();
        var blit = Blit();
        SendCopyBufferToTexture(blit, MetalSelectors.CopyFromBufferToTexture,
            chunk.Buffer, (ulong)offset, (ulong)pitch, (ulong)(pitch * region.Height),
            new MTLSize(region.Width, region.Height), dstHandle, 0, 0, new MTLOrigin(region.X, region.Y));
    }

    public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var s = (MetalTexture)source;
        var d = (MetalTexture)destination;
        if (s.Format != d.Format) throw new ArgumentException("Texture formats must match.", nameof(destination));
        if (sourceRect.IsEmpty) return;
        if (sourceRect.X < 0 || sourceRect.Y < 0 || sourceRect.Right > s.Width || sourceRect.Bottom > s.Height
            || destinationX < 0 || destinationY < 0 || destinationX + sourceRect.Width > d.Width || destinationY + sourceRect.Height > d.Height)
            throw new ArgumentOutOfRangeException(nameof(sourceRect));
        var srcHandle = s.RequireHandle();
        var dstHandle = d.RequireHandle();
        RecordGpuTextureUse(s);
        RecordGpuTextureUse(d);
        var blit = Blit();
        SendCopyTextureToTexture(blit, MetalSelectors.CopyFromTextureToTexture,
            srcHandle, 0, 0, new MTLOrigin(sourceRect.X, sourceRect.Y), new MTLSize(sourceRect.Width, sourceRect.Height),
            dstHandle, 0, 0, new MTLOrigin(destinationX, destinationY));
    }

    public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var t = (MetalTexture)texture;
        rect = rect.Intersect(new PixelRect(0, 0, t.Width, t.Height));
        var readback = new MetalReadback(_device, rect.Size, t.Format);
        if (rect.IsEmpty) return readback;
        var srcHandle = t.RequireHandle();
        RecordGpuTextureUse(t);
        var blit = Blit();
        SendCopyTextureToBuffer(blit, MetalSelectors.CopyFromTextureToBuffer,
            srcHandle, 0, 0, new MTLOrigin(rect.X, rect.Y), new MTLSize(rect.Width, rect.Height),
            readback.Buffer, 0, (ulong)readback.RowBytes, (ulong)(readback.RowBytes * rect.Height));
        _hasReadback = true;
        readback.Attach(this);
        return readback;
    }

    internal MetalSubmission? Submission { get; private set; }

    public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
    {
        ThrowIfDone();
        ThrowIfInPass();
        EndBlit();
        var target = (MetalTexture)desc.Target;
        if ((target.Usage & GpuTextureUsage.RenderTarget) == 0) throw new ArgumentException("The texture is not a render target.", nameof(desc));
        var targetHandle = target.RequireHandle();
        RecordGpuTextureUse(target);
        IntPtr encoder;
        using (AutoreleasePool.Push())
        {
            if (_usedPassSampling && ConfigurePassSampling is null)
            {
                ReleaseRenderPassDesc();
                _usedPassSampling = false;
            }
            if (_renderPassDesc == IntPtr.Zero)
            {
                _renderPassDesc = Retain(Send(Class("MTLRenderPassDescriptor"), MetalSelectors.RenderPassDescriptor));
                _renderPassColor0 = Send(Send(_renderPassDesc, MetalSelectors.ColorAttachments), MetalSelectors.ObjectAtIndexedSubscript, 0UL);
            }
            var a0 = _renderPassColor0;
            SendVoid(a0, MetalSelectors.SetTexture, targetHandle);
            SendVoid(a0, MetalSelectors.SetLoadAction, desc.Load switch
            {
                GpuLoadAction.Clear => Mtl.LoadActionClear,
                GpuLoadAction.DontCare => Mtl.LoadActionDontCare,
                _ => Mtl.LoadActionLoad,
            });
            SendVoid(a0, MetalSelectors.SetStoreAction, Mtl.StoreActionStore);
            if (desc.Load == GpuLoadAction.Clear)
            {
                var c = desc.ClearColor;
                float a = Clamp01(c.A);
                SendClearColor(a0, MetalSelectors.SetClearColor, new MTLClearColor
                {
                    Red = Clamp01(c.R) * a, Green = Clamp01(c.G) * a, Blue = Clamp01(c.B) * a, Alpha = a,
                });
            }
            if (ConfigurePassSampling is { } configureSampling)
            {
                _usedPassSampling = true;
                configureSampling(_renderPassDesc, true);
            }
            encoder = Retain(Send(_commandBuffer, MetalSelectors.RenderCommandEncoderWithDescriptor, _renderPassDesc));
        }
        if (encoder == IntPtr.Zero) throw new GpuException("Could not create a Metal render command encoder.");
        var rpObj = _reusablePass ??= new MetalRenderPass(this, _device);
        rpObj.Reset(encoder, target);
        _pass = rpObj;
        return _pass;
    }

    static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    internal void PassEnded(MetalRenderPass pass)
    {
        if (_pass == pass)
        {
            _pass = null;
            FlushPendingSignalEvents();
        }
    }

    public override bool AcquireExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        ThrowIfDone();
        if (sync.Kind == ExternalGpuSyncKind.None || sync.Kind == ExternalGpuSyncKind.ImplicitSameQueue)
            return true;
        if (sync.Kind != ExternalGpuSyncKind.MetalSharedEvent || sync.SyncHandle == 0)
            return false;
        if (_pass != null)
            return false;
        EndBlit();
        SendVoid(_commandBuffer, MetalSelectors.EncodeWaitForEvent, (IntPtr)sync.SyncHandle, sync.AcquireKey);
        return true;
    }

    public override void ReleaseExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        ThrowIfDone();
        if (sync.Kind != ExternalGpuSyncKind.MetalSharedEvent || sync.SyncHandle == 0)
            return;
        if (_pass != null)
        {
            _pendingSignalEvents ??= new List<(IntPtr, ulong)>();
            _pendingSignalEvents.Add((Retain((IntPtr)sync.SyncHandle), sync.ReleaseKey));
            return;
        }
        EndBlit();
        SendVoid(_commandBuffer, MetalSelectors.EncodeSignalEvent, (IntPtr)sync.SyncHandle, sync.ReleaseKey);
    }

    void FlushPendingSignalEvents()
    {
        if (_pendingSignalEvents is null || _pendingSignalEvents.Count == 0) return;
        EndBlit();
        for (int i = 0; i < _pendingSignalEvents.Count; i++)
        {
            var (ev, val) = _pendingSignalEvents[i];
            if (_commandBuffer != IntPtr.Zero)
                SendVoid(_commandBuffer, MetalSelectors.EncodeSignalEvent, ev, val);
            Release(ev);
        }
        _pendingSignalEvents.Clear();
    }

    void DiscardPendingSignalEvents()
    {
        if (_pendingSignalEvents is null || _pendingSignalEvents.Count == 0) return;
        for (int i = 0; i < _pendingSignalEvents.Count; i++)
            Release(_pendingSignalEvents[i].Event);
        _pendingSignalEvents.Clear();
    }

    public override void Present(GpuSwapchain swapchain)
    {
        ThrowIfDone();
        _present = (MetalSwapchain)swapchain;
    }

    public override GpuSubmission Submit()
    {
        ThrowIfDone();
        if (_pass != null) throw new InvalidOperationException("End the render pass before submitting.");
        if (_present is { CapturePresentedFrames: true } capture && capture.CurrentTexture is { } presented)
            capture.SetCapture(ReadTexture(presented, new PixelRect(0, 0, presented.Width, presented.Height)));
        EndBlit();
        FlushPendingSignalEvents();
        IntPtr drawable = _present?.TakeDrawable() ?? IntPtr.Zero;
        // presentsWithTransaction：提交并等待调度后在本线程呈现，新帧随当前 CA 事务上屏（见 MetalSwapchain 说明）
        bool withTransaction = drawable != IntPtr.Zero && _present!.PresentsWithTransaction;
        if (drawable != IntPtr.Zero && !withTransaction) SendVoid(_commandBuffer, MetalSelectors.PresentDrawable, drawable);
        SendVoid(_commandBuffer, MetalSelectors.Commit);
        if (withTransaction)
        {
            SendVoid(_commandBuffer, MetalSelectors.WaitUntilScheduled);
            SendVoid(drawable, MetalSelectors.Present);
        }
        Release(drawable);
        // 解除描述符对上一帧可绘制纹理的引用；保留描述符本体供复用池在下一帧免分配复用
        if (_renderPassColor0 != IntPtr.Zero)
            SendVoid(_renderPassColor0, MetalSelectors.SetTexture, IntPtr.Zero);
        ulong serial = _device.NextSubmissionSerial();
        foreach (var used in _gpuUsedTextures)
            used.LastGpuUseSerial = serial;
        _gpuUsedTextures.Clear();
        MetalSubmission submission = _chunks.Count switch
        {
            0 => new MetalSubmission(_commandBuffer, serial, null, null),
            1 => new MetalSubmission(_commandBuffer, serial, _chunks[0], null),
            _ => new MetalSubmission(_commandBuffer, serial, null, _chunks.ToArray()),
        };
        _commandBuffer = IntPtr.Zero;
        _present = null;
        _chunks.Clear();
        _done = true;
        Submission = submission;
        _device.Track(submission);
        return submission;
    }

    IntPtr Blit()
    {
        if (_blit != IntPtr.Zero) return _blit;
        using (AutoreleasePool.Push())
        {
            if (ConfigurePassSampling is { } sample)
            {
                var desc = Send(Class("MTLBlitPassDescriptor"), MetalSelectors.BlitPassDescriptor);
                sample(desc, false);
                _blit = Retain(Send(_commandBuffer, MetalSelectors.BlitCommandEncoderWithDescriptor, desc));
            }
            else
                _blit = Retain(Send(_commandBuffer, MetalSelectors.BlitCommandEncoder));
        }
        if (_blit == IntPtr.Zero) throw new GpuException("Could not create a Metal blit encoder.");
        return _blit;
    }

    void EndBlit()
    {
        if (_blit == IntPtr.Zero) return;
        SendVoid(_blit, MetalSelectors.EndEncoding);
        Release(_blit);
        _blit = IntPtr.Zero;
    }

    void ReleaseRenderPassDesc()
    {
        if (_renderPassDesc == IntPtr.Zero) return;
        if (_renderPassColor0 != IntPtr.Zero)
            SendVoid(_renderPassColor0, MetalSelectors.SetTexture, IntPtr.Zero);
        Release(_renderPassDesc);
        _renderPassDesc = IntPtr.Zero;
        _renderPassColor0 = IntPtr.Zero;
    }

    void ThrowIfDone()
    {
        if (_done) throw new InvalidOperationException("The command list has already been submitted or disposed.");
    }

    void ThrowIfInPass()
    {
        if (_pass != null) throw new InvalidOperationException("This operation is not allowed while a render pass is open.");
    }

    public override void Dispose()
    {
        if (!_done)
        {
            _done = true;
            _pass?.Abandon();
            _pass = null;
            DiscardPendingSignalEvents();
            EndBlit();
            if (_renderPassColor0 != IntPtr.Zero)
                SendVoid(_renderPassColor0, MetalSelectors.SetTexture, IntPtr.Zero);
            // 未提交的命令缓冲直接丢弃；上传块没有被 GPU 使用，立即归还
            Release(_commandBuffer);
            _commandBuffer = IntPtr.Zero;
            _present = null;
            _gpuUsedTextures.Clear();
            for (int i = 0; i < _chunks.Count; i++) { _chunks[i].Used = 0; _device.ReturnChunkIfUnused(_chunks[i]); }
            _chunks.Clear();
        }
        if (!_returnedToPool)
        {
            _returnedToPool = true;
            if (_usedPassSampling)
            {
                ReleaseRenderPassDesc();
                _usedPassSampling = false;
            }
            if (!_hasReadback && _device.TryReturnCommandList(this))
                return;
            ReleaseRenderPassDesc();
        }
    }
}

internal sealed unsafe class MetalRenderPass : GpuRenderPass
{
    readonly MetalCommandList _owner;
    readonly MetalDevice _device;
    MetalTexture _target = null!;
    IntPtr _encoder;

    public MetalRenderPass(MetalCommandList owner, MetalDevice device)
    {
        _owner = owner;
        _device = device;
    }

    internal void Reset(IntPtr encoder, MetalTexture target)
    {
        _encoder = encoder;
        _target = target;
    }

    public override GpuTexture Target => _target;

    IntPtr Encoder => _encoder != IntPtr.Zero ? _encoder : throw new InvalidOperationException("The render pass has ended.");

    public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) =>
        SendVoid(Encoder, MetalSelectors.SetRenderPipelineState, _device.Pipeline(kind, blend, _target.Format));

    public override void SetScissor(PixelRect rect)
    {
        rect = rect.Intersect(new PixelRect(0, 0, _target.Width, _target.Height));
        // Metal 不接受空的裁剪矩形：用 1×1 并在调用方跳过绘制
        if (rect.IsEmpty) rect = new PixelRect(0, 0, 1, 1);
        SendScissor(Encoder, MetalSelectors.SetScissorRect, new MTLScissorRect
        {
            X = (ulong)rect.X, Y = (ulong)rect.Y, Width = (ulong)rect.Width, Height = (ulong)rect.Height,
        });
    }

    public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
    {
        // 所有 Metal 着色器均使用 constexpr sampler（无 [[sampler(N)]] 绑定），省去多余的 ObjC 采样器分发调用
        var t = (MetalTexture)texture;
        var handle = t.RequireHandle();
        _owner.RecordGpuTextureUse(t);
        SendVoid(Encoder, MetalSelectors.SetFragmentTextureAtIndex, handle, (ulong)slot);
    }

    public override void SetBuffer(int slot, in GpuBufferRange range)
    {
        var enc = Encoder;
        var b = (MetalBuffer)range.Buffer;
        // buffer(2)（ClipShapeSlot）仅在片元着色器中读取，无需多余的顶点阶段绑定调用
        if (slot != GpuQuadUniforms.ClipShapeSlot)
            SendVoid(enc, MetalSelectors.SetVertexBufferOffsetAtIndex, b.Handle, (ulong)range.Offset, (ulong)slot);
        SendVoid(enc, MetalSelectors.SetFragmentBufferOffsetAtIndex, b.Handle, (ulong)range.Offset, (ulong)slot);
    }

    public override void SetUniforms(int slot, ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096) throw new ArgumentOutOfRangeException(nameof(data), "Uniform data is limited to 4 KB.");
        var enc = Encoder;
        fixed (byte* p = data)
        {
            SendVoid(enc, MetalSelectors.SetVertexBytesLengthAtIndex, p, (ulong)data.Length, (ulong)slot);
            SendVoid(enc, MetalSelectors.SetFragmentBytesLengthAtIndex, p, (ulong)data.Length, (ulong)slot);
        }
    }

    public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
    {
        if (vertexCount <= 0 || instanceCount <= 0) return;
        SendVoid(Encoder, MetalSelectors.DrawPrimitives,
            Mtl.PrimitiveTypeTriangleStrip, 0UL, (ulong)vertexCount, (ulong)instanceCount, (ulong)firstInstance);
    }

    public override void End()
    {
        if (_encoder == IntPtr.Zero) return;
        SendVoid(_encoder, MetalSelectors.EndEncoding);
        Release(_encoder);
        _encoder = IntPtr.Zero;
        _target = null!;
        _owner.PassEnded(this);
    }

    internal void Abandon() => End();
}

internal sealed class MetalSubmission : GpuSubmission
{
    IntPtr _commandBuffer;
    UploadChunk? _singleChunk;
    UploadChunk[]? _extraChunks;
    TimeSpan? _gpuTime;

    public MetalSubmission(IntPtr commandBuffer, ulong serial, UploadChunk? singleChunk, UploadChunk[]? extraChunks)
    {
        _commandBuffer = commandBuffer;
        Serial = serial;
        _singleChunk = singleChunk;
        _extraChunks = extraChunks;
    }

    internal static MetalSubmission CreateFailedForTest(ulong serial, string errorMessage, bool transient = false) =>
        new(IntPtr.Zero, serial, null, null) { ErrorMessage = errorMessage, IsTransientFailure = transient };

    public ulong Serial { get; }

    public string? ErrorMessage { get; private set; }
    public bool Failed => ErrorMessage is not null;

    /// <summary>是否为可恢复的瞬时拒绝（例如 iOS 切后台时触发的 <c>MTLCommandBufferErrorNotPermitted</c>），不应导致永久回退软件渲染。</summary>
    public bool IsTransientFailure { get; private set; }

    public override bool IsCompleted
    {
        get
        {
            if (_commandBuffer == IntPtr.Zero) return true;
            ulong status = SendULong(_commandBuffer, MetalSelectors.Status);
            if (status < Mtl.CommandBufferStatusCompleted) return false;
            Finish(status);
            return true;
        }
    }

    public override TimeSpan? GpuTime => _gpuTime;

    public override void Wait()
    {
        WaitNoThrow();
        if (ErrorMessage is not null) throw new GpuException("GPU command buffer failed: " + ErrorMessage);
    }

    internal void WaitNoThrow()
    {
        if (_commandBuffer == IntPtr.Zero) return;
        SendVoid(_commandBuffer, MetalSelectors.WaitUntilCompleted);
        Finish(SendULong(_commandBuffer, MetalSelectors.Status));
    }

    void Finish(ulong status)
    {
        if (_commandBuffer == IntPtr.Zero) return;
        if (status == Mtl.CommandBufferStatusError)
        {
            using (AutoreleasePool.Push())
            {
                IntPtr error = Send(_commandBuffer, MetalSelectors.Error);
                if (error != IntPtr.Zero)
                {
                    long code = SendLong(error, MetalSelectors.Code);
                    string? domain = GetString(Send(error, MetalSelectors.Domain));
                    IsTransientFailure = code == Mtl.CommandBufferErrorNotPermitted
                        && string.Equals(domain, "MTLCommandBufferErrorDomain", StringComparison.Ordinal);
                }
                ErrorMessage = ErrorDescription(error) ?? "unknown error";
            }
        }
        else
        {
            double start = SendDouble(_commandBuffer, MetalSelectors.GpuStartTime);
            double end = SendDouble(_commandBuffer, MetalSelectors.GpuEndTime);
            if (end > start && start > 0) _gpuTime = TimeSpan.FromTicks((long)((end - start) * TimeSpan.TicksPerSecond));
        }
        Release(_commandBuffer);
        _commandBuffer = IntPtr.Zero;
    }

    internal void ReturnChunksTo(MetalDevice device)
    {
        if (_singleChunk is { } single)
        {
            _singleChunk = null;
            single.Used = 0;
            device.ReturnChunk(single);
            return;
        }
        if (_extraChunks is { } chunks)
        {
            _extraChunks = null;
            for (int i = 0; i < chunks.Length; i++)
            {
                chunks[i].Used = 0;
                device.ReturnChunk(chunks[i]);
            }
        }
    }
}

internal sealed unsafe class MetalReadback : GpuReadback
{
    MetalCommandList? _owner;

    public MetalReadback(MetalDevice device, PixelSize size, GpuTextureFormat format) : base(size, format)
    {
        Buffer = size.IsEmpty ? IntPtr.Zero : device.CreateReadbackBuffer(RowBytes * size.Height);
    }

    public IntPtr Buffer { get; private set; }

    internal void Attach(MetalCommandList owner) => _owner = owner;

    public override void CopyTo(Span<byte> destination, int destinationRowBytes)
    {
        if (Size.IsEmpty) return;
        if (Buffer == IntPtr.Zero) throw new ObjectDisposedException(nameof(GpuReadback));
        var submission = _owner?.Submission ?? throw new InvalidOperationException("Submit the command list before reading back.");
        submission.Wait();
        if (destinationRowBytes < RowBytes) throw new ArgumentOutOfRangeException(nameof(destinationRowBytes));
        if (destination.Length < (long)destinationRowBytes * (Size.Height - 1) + RowBytes)
            throw new ArgumentException("Destination is too small.", nameof(destination));
        var src = (byte*)Send(Buffer, MetalSelectors.Contents);
        for (int y = 0; y < Size.Height; y++)
            new ReadOnlySpan<byte>(src + (long)y * RowBytes, RowBytes).CopyTo(destination.Slice(y * destinationRowBytes, RowBytes));
    }

    public override void Dispose()
    {
        Release(Buffer);
        Buffer = IntPtr.Zero;
    }
}
