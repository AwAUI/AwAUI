using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// 一个 D3D11 命令列表。命令直接录制到设备的立即上下文（录制顺序即执行顺序），
/// 因此 <see cref="SetTexture"/> 之后的绘制看到的是最新状态；<see cref="Submit"/> 结束时间戳查询、
/// 呈现交换链并返回一个可等待的 <see cref="GpuSubmission"/>。
/// <para>
/// 与 Metal 参考实现相同的使用约束：同一时间最多一个打开的渲染通道；上传 / 拷贝 / 回读在通道之外。
/// 直接录制意味着 <see cref="Dispose"/> 不会撤销已经进入 GPU 队列的绘制（调用方只在失败路径上丢弃命令列表）。
/// </para>
/// </summary>
internal sealed class D3D11CommandList : GpuCommandList
{
    readonly D3D11Device _device;
    readonly IntPtr _context;
    readonly List<UploadChunk> _chunks = new List<UploadChunk>(2);
    UploadChunk? _mappedChunk;
    IntPtr _mappedData;
    D3D11RenderPass? _pass;
    D3D11Swapchain? _present;
    IntPtr _disjoint;
    IntPtr _timestampStart;
    IntPtr _timestampEnd;
    bool _done;

    internal D3D11CommandList(D3D11Device device)
    {
        _device = device;
        _context = device.Context;
        if (device.Capabilities.SupportsGpuTimestamps)
        {
            if (device.RentTimestampQueries(out _disjoint, out _timestampStart, out _timestampEnd))
            {
                Com.Begin(_context, _disjoint);
                Com.End(_context, _timestampStart);
            }
        }
        device.RecordingCommandLists++;
    }

    internal D3D11Submission? Submission { get; private set; }

    public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
    {
        ThrowIfDone();
        if (alignment < 16 || (alignment & (alignment - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(alignment));

        int size = Math.Max(1, data.Length);
        var (chunk, offset) = Allocate(size, alignment);
        if (!ReferenceEquals(_mappedChunk, chunk))
        {
            UnmapActiveChunk();
            var mapped = default(D3D11MappedSubresource);
            int mapType = offset == 0 ? D3D11Constants.MapWriteDiscard : D3D11Constants.MapWriteNoOverwrite;
            int hr = unsafe(Com.Map(_context, chunk.Buffer, 0, mapType, 0, &mapped));
            if (hr < 0) throw new GpuException($"Could not map an upload buffer (HRESULT 0x{hr:X8}).");
            _mappedChunk = chunk;
            _mappedData = mapped.Data;
        }
        if (data.Length > 0)
        {
            fixed (byte* source = data)
                unsafe { Buffer.MemoryCopy(source, (byte*)_mappedData + offset, size, data.Length); }
        }
        return new GpuBufferRange(chunk.Wrapper, offset, data.Length);
    }

    void UnmapActiveChunk()
    {
        if (_mappedChunk is null) return;
        Com.Unmap(_context, _mappedChunk.Buffer, 0);
        _mappedChunk = null;
        _mappedData = IntPtr.Zero;
    }

    (UploadChunk Chunk, int Offset) Allocate(int size, int alignment)
    {
        if (_chunks.Count > 0)
        {
            var last = _chunks[_chunks.Count - 1];
            int offset = D3D11Mappings.AlignUp(last.Used, alignment);
            if (offset + size <= last.Size)
            {
                last.Used = offset + size;
                return (last, offset);
            }
        }
        var chunk = _device.RentChunk(size);
        chunk.Used = size;
        _chunks.Add(chunk);
        return (chunk, 0);
    }

    public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var target = (D3D11Texture)texture;
        if (region.IsEmpty) return;
        if (region.X < 0 || region.Y < 0 || region.Right > target.Width || region.Bottom > target.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        int bpp = GpuTexture.BytesPerPixel(target.Format);
        int tight = region.Width * bpp;
        if (rowBytes < tight) throw new ArgumentOutOfRangeException(nameof(rowBytes));
        long needed = (long)rowBytes * (region.Height - 1) + tight;
        if (data.Length < needed) throw new ArgumentException("Not enough pixel data for the region.", nameof(data));

        var box = new D3D11Box
        {
            Left = (uint)region.X,
            Top = (uint)region.Y,
            Front = 0,
            Right = (uint)region.Right,
            Bottom = (uint)region.Bottom,
            Back = 1,
        };
        IntPtr dstHandle = target.GetLiveHandle();
        fixed (byte* source = data)
        {
            unsafe { Com.UpdateSubresource(_context, dstHandle, 0, &box, source, (uint)rowBytes, 0); }
        }
    }

    public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var src = (D3D11Texture)source;
        var dst = (D3D11Texture)destination;
        if (src.Format != dst.Format) throw new ArgumentException("Texture formats must match.", nameof(destination));
        if (sourceRect.IsEmpty) return;
        if (sourceRect.X < 0 || sourceRect.Y < 0 || sourceRect.Right > src.Width || sourceRect.Bottom > src.Height
            || destinationX < 0 || destinationY < 0
            || destinationX + sourceRect.Width > dst.Width || destinationY + sourceRect.Height > dst.Height)
            throw new ArgumentOutOfRangeException(nameof(sourceRect));

        var box = new D3D11Box
        {
            Left = (uint)sourceRect.X,
            Top = (uint)sourceRect.Y,
            Front = 0,
            Right = (uint)sourceRect.Right,
            Bottom = (uint)sourceRect.Bottom,
            Back = 1,
        };
        IntPtr dstHandle = dst.GetLiveHandle();
        IntPtr srcHandle = src.GetLiveHandle();
        unsafe { Com.CopySubresourceRegion(_context, dstHandle, 0, (uint)destinationX, (uint)destinationY, 0, srcHandle, 0, &box); }
    }

    public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var target = (D3D11Texture)texture;
        rect = rect.Intersect(new PixelRect(0, 0, target.Width, target.Height));
        var readback = new D3D11Readback(_device, rect.Size, target.Format);
        if (!rect.IsEmpty)
        {
            int physicalFormat = D3D11Mappings.ToPhysicalDxgiFormat(target.Format);
            IntPtr staging = _device.RentStagingTexture(rect.Width, rect.Height, physicalFormat);
            readback.AttachStaging(staging, rect.Width, rect.Height, physicalFormat);
            var box = new D3D11Box
            {
                Left = (uint)rect.X,
                Top = (uint)rect.Y,
                Front = 0,
                Right = (uint)rect.Right,
                Bottom = (uint)rect.Bottom,
                Back = 1,
            };
            IntPtr srcHandle = target.GetLiveHandle();
            unsafe { Com.CopySubresourceRegion(_context, staging, 0, 0, 0, 0, srcHandle, 0, &box); }
        }
        readback.Attach(this);
        return readback;
    }

    public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
    {
        ThrowIfDone();
        ThrowIfInPass();
        UnmapActiveChunk();
        var target = (D3D11Texture)desc.Target;
        IntPtr rtv = target.GetLiveRenderTargetView();
        if ((target.Usage & GpuTextureUsage.RenderTarget) == 0 || rtv == IntPtr.Zero)
            throw new ArgumentException("The texture is not a render target.", nameof(desc));

        // 先解除所有着色器资源绑定：上一帧用过的纹理可能即将作为渲染目标（D3D11 不允许同一资源同时作为 SRV 与 RTV）。
        Span<IntPtr> noneSpan = stackalloc IntPtr[6];
        noneSpan.Clear();
        var viewport = new D3D11Viewport
        {
            TopLeftX = 0,
            TopLeftY = 0,
            Width = target.Width,
            Height = target.Height,
            MinDepth = 0,
            MaxDepth = 1,
        };
        var full = new D3D11Rect { Left = 0, Top = 0, Right = target.Width, Bottom = target.Height };
        IntPtr uniforms = _device.UniformBuffer;
        IntPtr bases = _device.BufferBasesBuffer;
        IntPtr linearSampler = _device.Sampler(GpuSamplerFilter.Linear);
        unsafe
        {
            fixed (IntPtr* none = noneSpan)
            {
                Com.VSSetShaderResources(_context, 0, 6, none);
                Com.PSSetShaderResources(_context, 0, 6, none);
            }
            rtv = target.GetLiveRenderTargetView();
            Com.OMSetRenderTargets(_context, 1, &rtv, IntPtr.Zero);
            Com.RSSetViewports(_context, 1, &viewport);
            Com.RSSetScissorRects(_context, 1, &full);
            Com.RSSetState(_context, _device.RasterizerState);
            // 常量缓冲在通道开始时绑定；SetUniforms / SetBuffer 之后只更新内容；s0 固定绑定线性采样器供滤镜/融合图层采样。
            Com.VSSetConstantBuffers(_context, 0, 1, &uniforms);
            Com.PSSetConstantBuffers(_context, 0, 1, &uniforms);
            Com.VSSetConstantBuffers(_context, 1, 1, &bases);
            Com.PSSetConstantBuffers(_context, 1, 1, &bases);
            Com.PSSetSamplers(_context, 0, 1, &linearSampler);
        }

        if (desc.Load == GpuLoadAction.Clear)
        {
            Span<float> clear = stackalloc float[4];
            D3D11Mappings.PremultiplyClearColor(desc.ClearColor, clear);
            fixed (float* p = clear)
                unsafe { Com.ClearRenderTargetView(_context, target.GetLiveRenderTargetView(), p); }
        }

        _pass = _device.RentRenderPass(this, target);
        return _pass;
    }

    internal void PassEnded(D3D11RenderPass pass)
    {
        if (_pass == pass)
        {
            _pass = null;
            _device.ReturnRenderPass(pass);
        }
    }

    public override void Present(GpuSwapchain swapchain)
    {
        ThrowIfDone();
        _present = (D3D11Swapchain)swapchain;
    }

    public override bool AcquireExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        ThrowIfDone();
        if (sync.Kind == ExternalGpuSyncKind.None || sync.Kind == ExternalGpuSyncKind.ImplicitSameQueue)
            return true;
        if (sync.Kind != ExternalGpuSyncKind.DxgiKeyedMutex)
            return false;
        if (texture is not D3D11Texture d3dTex || d3dTex.KeyedMutex == IntPtr.Zero)
            return false;
        int hr = Com.KeyedMutexAcquireSync(d3dTex.KeyedMutex, sync.AcquireKey, sync.EffectiveTimeoutMs);
        return hr == D3D11Constants.S_OK;
    }

    public override void ReleaseExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        ThrowIfDone();
        if (sync.Kind != ExternalGpuSyncKind.DxgiKeyedMutex)
            return;
        if (texture is not D3D11Texture d3dTex || d3dTex.KeyedMutex == IntPtr.Zero)
            return;
        Com.KeyedMutexReleaseSync(d3dTex.KeyedMutex, sync.ReleaseKey);
    }

    public override GpuSubmission Submit()
    {
        ThrowIfDone();
        if (_pass is not null) throw new InvalidOperationException("End the render pass before submitting.");
        UnmapActiveChunk();

        if (_timestampStart != IntPtr.Zero)
        {
            Com.End(_context, _timestampEnd);
            Com.End(_context, _disjoint);
        }

        // 仅在设备已标记丢失或查询失败时才调用 GetDeviceRemovedReason，避免每帧无条件 COM 轮询。
        bool deviceLost = _device.IsLost;

        // 事件查询必须在 Present 之前插入立即上下文并登记进 _inFlight：
        // 1) Present 会刷新当前命令缓冲，把事件查询随本帧命令一并提交到 GPU（不滞留到下次 Flush）；
        // 2) 即使 Present 抛异常或触发同步窗口重入，本帧已录制的上传块与查询仍受 _inFlight 追踪，
        //    不会被异常路径的 Dispose 提前归还复用，也不会被 Resize 的 WaitIdle 漏等。
        IntPtr eventQuery = IntPtr.Zero;
        bool hasEvent = _device.RentEventQuery(out eventQuery);
        if (hasEvent) Com.End(_context, eventQuery);
        else deviceLost = true;

        var submission = new D3D11Submission(
            _device, _context, eventQuery,
            _timestampStart, _timestampEnd, _disjoint,
            _chunks.Count == 0 ? Array.Empty<UploadChunk>() : _chunks.ToArray());
        _timestampStart = _timestampEnd = _disjoint = IntPtr.Zero;
        if (deviceLost) submission.MarkDeviceLost();

        _done = true;
        _device.RecordingCommandLists--;
        _chunks.Clear();
        Submission = submission;
        _device.Track(submission);

        try
        {
            _present?.PresentFrame();
        }
        catch
        {
            if (_device.IsLost) submission.MarkDeviceLost();
            throw;
        }

        if (deviceLost || _device.IsLost)
        {
            submission.MarkDeviceLost();
            _device.NotifyDeviceLost("the Direct3D 11 device was removed");
        }
        return submission;
    }

    void ReleaseQueries()
    {
        _device.ReturnTimestampQueries(_disjoint, _timestampStart, _timestampEnd);
        _disjoint = _timestampStart = _timestampEnd = IntPtr.Zero;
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
        _device.RecordingCommandLists--;
        _pass?.Abandon();
        _pass = null;
        UnmapActiveChunk();

        bool hadWork = _chunks.Count > 0 || _timestampStart != IntPtr.Zero;
        if (_timestampStart != IntPtr.Zero && !_device.IsDisposed)
        {
            // 构造时已调用 Com.Begin(_context, _disjoint)，弃置时必须配对 End 避免下帧复用同一查询出错。
            Com.End(_context, _timestampEnd);
            Com.End(_context, _disjoint);
        }

        if (hadWork && !_device.IsDisposed && !_device.IsLost)
        {
            // 已直接录制到立即上下文的命令无法撤销：插入事件查询并交给 _inFlight 追踪，待 GPU 完成后再回收上传块与查询。
            IntPtr eventQuery = IntPtr.Zero;
            bool hasEvent = _device.RentEventQuery(out eventQuery);
            if (hasEvent) Com.End(_context, eventQuery);
            var abandoned = new D3D11Submission(
                _device, _context, eventQuery,
                _timestampStart, _timestampEnd, _disjoint,
                _chunks.Count == 0 ? Array.Empty<UploadChunk>() : _chunks.ToArray());
            _timestampStart = _timestampEnd = _disjoint = IntPtr.Zero;
            if (!hasEvent) abandoned.MarkDeviceLost();
            _chunks.Clear();
            _device.Track(abandoned);
            return;
        }

        ReleaseQueries();
        foreach (var chunk in _chunks)
        {
            chunk.Used = 0;
            _device.ReturnChunkIfUnused(chunk);
        }
        _chunks.Clear();
    }
}

internal sealed class D3D11RenderPass : GpuRenderPass
{
    D3D11CommandList _owner;
    readonly D3D11Device _device;
    D3D11Texture _target;
    readonly IntPtr _context;
    bool _ended;
    bool _pipelineSet;
    GpuPipelineKind _currentPipeline;
    GpuBlendState _currentBlend;
    bool _scissorSet;
    PixelRect _currentScissor;
    readonly IntPtr[] _boundSrvs = new IntPtr[4];
    readonly IntPtr[] _boundSamplers = new IntPtr[4];
    IntPtr _instanceSrv;
    IntPtr _clipSrv;
    bool _bufferSrvsDirty;
    uint _instanceBase;
    uint _clipBase;
    // 已写进 b1 的实例基址（绝对值）。D3D11 的 SV_InstanceID 从 0 开始、不含 StartInstanceLocation，
    // 因此每次绘制的实例基址 = 缓冲范围基址 + firstInstance × _instanceWords（见 DrawInstanced）。
    uint _publishedInstanceBase;
    uint _publishedClipBase;
    uint _instanceWords = D3D11Shaders.InstanceWords;
    bool _basesDirty;

    public D3D11RenderPass(D3D11CommandList owner, D3D11Device device, D3D11Texture target)
    {
        _owner = owner;
        _device = device;
        _target = target;
        _context = device.Context;
        _basesDirty = true;
    }

    internal void Reset(D3D11CommandList owner, D3D11Texture target)
    {
        _owner = owner;
        _target = target;
        _ended = false;
        _pipelineSet = false;
        _scissorSet = false;
        Array.Clear(_boundSrvs, 0, _boundSrvs.Length);
        Array.Clear(_boundSamplers, 0, _boundSamplers.Length);
        _instanceSrv = IntPtr.Zero;
        _clipSrv = IntPtr.Zero;
        _bufferSrvsDirty = false;
        _instanceBase = 0;
        _clipBase = 0;
        _publishedInstanceBase = 0;
        _publishedClipBase = 0;
        _instanceWords = D3D11Shaders.InstanceWords;
        _basesDirty = true;
    }

    IntPtr Context => _ended ? throw new InvalidOperationException("The render pass has ended.") : _context;

    public override GpuTexture Target => _target;

    public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        var context = Context;
        if (_pipelineSet && _currentPipeline == kind && _currentBlend == blend) return;
        if (!_pipelineSet || _currentPipeline != kind)
        {
            if (kind == GpuPipelineKind.Quad)
            {
                Com.VSSetShader(context, _device.VertexShader);
                Com.PSSetShader(context, _device.PixelShader);
                _instanceWords = D3D11Shaders.InstanceWords;
            }
            else if (kind == GpuPipelineKind.QuadFast)
            {
                Com.VSSetShader(context, _device.VertexShader);
                Com.PSSetShader(context, _device.PixelFastShader);
                _instanceWords = D3D11Shaders.InstanceWords;
            }
            else if (kind is GpuPipelineKind.QuadFilter or GpuPipelineKind.QuadGlass)
            {
                Com.VSSetShader(context, _device.VertexShader);
                Com.PSSetShader(context, kind == GpuPipelineKind.QuadGlass ? _device.PixelGlassShader : _device.PixelFilterShader);
                _instanceWords = D3D11Shaders.InstanceWords;
            }
            else if (kind == GpuPipelineKind.QuadLcd)
            {
                Com.VSSetShader(context, _device.VertexShader);
                Com.PSSetShader(context, _device.PixelLcdShader);
                _instanceWords = D3D11Shaders.InstanceWords;
            }
            else if (kind == GpuPipelineKind.PerspectiveQuad)
            {
                Com.VSSetShader(context, _device.PerspectiveVertexShader);
                Com.PSSetShader(context, _device.PerspectivePixelShader);
                _instanceWords = D3D11Shaders.PerspectiveInstanceWords;
            }
            else if (kind == GpuPipelineKind.TriangleMesh)
            {
                Com.VSSetShader(context, _device.TriangleMeshVertexShader);
                Com.PSSetShader(context, _device.TriangleMeshPixelShader);
                _instanceWords = D3D11Shaders.TriangleMeshInstanceWords;
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }
            if (!_pipelineSet)
            {
                Com.IASetPrimitiveTopology(context, D3D11Constants.PrimitiveTopologyTriangleStrip);
                Com.RSSetState(context, _device.RasterizerState);
            }
        }
        if (!_pipelineSet || _currentBlend != blend)
            unsafe { Com.OMSetBlendState(context, _device.BlendState(blend), null, 0xFFFFFFFF); }
        _pipelineSet = true;
        _currentPipeline = kind;
        _currentBlend = blend;
    }

    public override void SetScissor(PixelRect rect)
    {
        rect = rect.Intersect(new PixelRect(0, 0, _target.Width, _target.Height));
        // D3D11 的裁剪矩形不能为空：用 1×1 并在调用方跳过绘制
        if (rect.IsEmpty) rect = new PixelRect(0, 0, 1, 1);
        if (_scissorSet && _currentScissor.Equals(rect)) return;
        _scissorSet = true;
        _currentScissor = rect;
        var scissor = new D3D11Rect { Left = rect.X, Top = rect.Y, Right = rect.Right, Bottom = rect.Bottom };
        unsafe { Com.RSSetScissorRects(Context, 1, &scissor); }
    }

    public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
    {
        var t = (D3D11Texture)texture;
        IntPtr srv = t.GetLiveShaderResourceView();
        if (srv == IntPtr.Zero)
            throw new ArgumentException("The texture does not have a shader resource view.", nameof(texture));
        uint register = (uint)(2 + slot);
        IntPtr sampler = _device.Sampler(filter);
        var context = Context;
        bool inCache = (uint)slot < (uint)_boundSrvs.Length;
        bool bindSrv = !inCache || _boundSrvs[slot] != srv;
        bool bindSampler = !inCache || _boundSamplers[slot] != sampler;
        if (bindSrv)
        {
            if (inCache) _boundSrvs[slot] = srv;
            unsafe { Com.PSSetShaderResources(context, register, 1, &srv); }
        }
        if (bindSampler)
        {
            if (inCache) _boundSamplers[slot] = sampler;
            unsafe { Com.PSSetSamplers(context, register, 1, &sampler); }
        }
    }

    public override void SetBuffer(int slot, in GpuBufferRange range)
    {
        var buffer = (D3D11Buffer)range.Buffer;
        if ((range.Offset & 15) != 0)
            throw new InvalidOperationException("Buffer ranges must be aligned to 16 bytes (Buffer<float4> view).");
        uint baseWord = (uint)(range.Offset / 16);
        if (slot == GpuQuadUniforms.InstanceSlot)
        {
            if (_instanceSrv != buffer.Srv) { _instanceSrv = buffer.Srv; _bufferSrvsDirty = true; }
            if (_instanceBase != baseWord) { _instanceBase = baseWord; _basesDirty = true; }
        }
        else if (slot == GpuQuadUniforms.ClipShapeSlot)
        {
            if (_clipSrv != buffer.Srv) { _clipSrv = buffer.Srv; _bufferSrvsDirty = true; }
            if (_clipBase != baseWord) { _clipBase = baseWord; _basesDirty = true; }
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(slot), "Unknown buffer slot.");
        }
        // SRV 绑定与常量缓冲 b1 更新统一延迟到 DrawInstanced，合并连续的 InstanceSlot + ClipShapeSlot 设置。
    }

    /// <summary>
    /// 把实例数组的绝对 float4 基址与裁剪形状基址写进常量缓冲 b1。D3D11 的 <c>SV_InstanceID</c>
    /// 是相对于本次绘制的（不含 <c>StartInstanceLocation</c>），所以绘制时传入的基址要加上 <c>firstInstance × 11</c>。
    /// </summary>
    void PublishBases(uint instanceWordBase)
    {
        if (!_basesDirty && _publishedInstanceBase == instanceWordBase && _publishedClipBase == _clipBase) return;
        int hr = _device.MapDynamic(_device.BufferBasesBuffer, out IntPtr mapped);
        if (hr < 0) throw new GpuException($"Could not map the buffer-bases constant buffer (HRESULT 0x{hr:X8}).");
        try
        {
            var data = unsafe(new Span<uint>((void*)mapped, 4));
            data[0] = instanceWordBase;
            data[1] = _clipBase;
            data[2] = 0;
            data[3] = 0;
        }
        finally
        {
            _device.Unmap(_device.BufferBasesBuffer);
        }
        _publishedInstanceBase = instanceWordBase;
        _publishedClipBase = _clipBase;
        _basesDirty = false;
    }

    const int UniformClearBytes = 256;

    public override void SetUniforms(int slot, ReadOnlySpan<byte> data)
    {
        if (slot != GpuQuadUniforms.Slot)
            throw new ArgumentOutOfRangeException(nameof(slot), "Unknown uniform slot.");
        if (data.Length > 4096) throw new ArgumentOutOfRangeException(nameof(data), "Uniform data is limited to 4 KB.");
        int hr = _device.MapDynamic(_device.UniformBuffer, out IntPtr mapped);
        if (hr < 0) throw new GpuException($"Could not map the uniform constant buffer (HRESULT 0x{hr:X8}).");
        try
        {
            var destination = unsafe(new Span<byte>((void*)mapped, 4096));
            data.CopyTo(destination);
            // WRITE_DISCARD 之后缓冲内容未定义。着色器只读声明的常量（目前 32 字节，与上传的数据等长）；
            // 保守起见把其后到 256 字节（常量缓冲偏移粒度，16 个寄存器）清零，而不是每次清满 4 KB。
            if (data.Length < UniformClearBytes) destination.Slice(data.Length, UniformClearBytes - data.Length).Clear();
        }
        finally
        {
            _device.Unmap(_device.UniformBuffer);
        }
    }

    public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
    {
        if (vertexCount <= 0 || instanceCount <= 0) return;
        var context = Context;
        if (_bufferSrvsDirty)
        {
            _bufferSrvsDirty = false;
            ReadOnlySpan<IntPtr> srvSpan = [_instanceSrv, _clipSrv];
            fixed (IntPtr* srvs = srvSpan)
            {
                unsafe
                {
                    Com.VSSetShaderResources(context, 0, 2, srvs);
                    Com.PSSetShaderResources(context, 0, 2, srvs);
                }
            }
        }
        // SV_InstanceID 从 0 开始（不含 StartInstanceLocation）：把 firstInstance 折算进常量缓冲里的实例基址。
        PublishBases(_instanceBase + (uint)firstInstance * _instanceWords);
        Com.DrawInstanced(context, (uint)vertexCount, (uint)instanceCount, 0, 0);
    }

    public override void End()
    {
        if (_ended) return;
        _ended = true;
        // 解绑颜色附件：接在通道之后的 CopyTexture / DstCopy / ResizeBuffers 可能要求纹理不再作为渲染目标绑定。
        unsafe { Com.OMSetRenderTargets(_context, 0, null, IntPtr.Zero); }
        var owner = _owner;
        _owner = null!;
        _target = null!;
        owner?.PassEnded(this);
    }

    internal void Abandon() => End();
}

internal sealed class D3D11Submission : GpuSubmission
{
    readonly D3D11Device _device;
    readonly IntPtr _context;
    IntPtr _event;
    IntPtr _timestampStart;
    IntPtr _timestampEnd;
    IntPtr _disjoint;
    UploadChunk[] _chunks;
    bool _finished;
    bool _deviceLost;
    bool _failed;
    string? _error;
    TimeSpan? _gpuTime;

    public D3D11Submission(D3D11Device device, IntPtr context, IntPtr eventQuery,
        IntPtr timestampStart, IntPtr timestampEnd, IntPtr disjoint, UploadChunk[] chunks)
    {
        _device = device;
        _context = context;
        _event = eventQuery;
        _timestampStart = timestampStart;
        _timestampEnd = timestampEnd;
        _disjoint = disjoint;
        _chunks = chunks;
    }

    public bool DeviceLost => _deviceLost;

    public override bool IsCompleted
    {
        get
        {
            if (_finished) return true;
            if (_event == IntPtr.Zero)
            {
                Finish(spinForTimestamps: false);
                return true;
            }
            int value = 0;
            int hr = unsafe(Com.GetData(_context, _event, &value, 4, D3D11Constants.AsyncGetDataDoNotFlush));
            if (hr == D3D11Constants.S_OK)
            {
                Finish(spinForTimestamps: false);
                return true;
            }
            if (hr < 0)
            {
                _failed = true;
                _deviceLost = IsDeviceLost(hr);
                _error = $"the completion query failed (HRESULT 0x{hr:X8})";
                Finish(spinForTimestamps: false);
                return true;
            }
            return false;
        }
    }

    public override TimeSpan? GpuTime => _gpuTime;

    public override void Wait()
    {
        WaitNoThrow(spinForTimestamps: true);
        if (_failed) throw new GpuException("GPU command list failed: " + (_error ?? "unknown error"));
    }

    internal void WaitNoThrow(bool spinForTimestamps = false)
    {
        if (_finished) return;
        if (_event != IntPtr.Zero)
        {
            int value = 0;
            // D3D11 GetData 即使 flags = 0 也不阻塞：GPU 未完成时会刷新命令缓冲并立即返回 S_FALSE(1)，必须轮询直到 S_OK 或错误。
            // 前 2 ms 使用 SpinWait / Thread.Yield，避免 Windows 时钟粒度下 Thread.Sleep(1) 引入 2–4 ms 唤醒抖动；
            // 超过 2 ms 的重帧再退避到 Sleep(1) 以免空转占满 CPU。
            uint flags = 0;
            int polls = 0;
            long yieldDeadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 500);
            int hr;
            while (true)
            {
                hr = unsafe(Com.GetData(_context, _event, &value, 4, flags));
                if (hr != D3D11Constants.S_FALSE) break;
                flags = D3D11Constants.AsyncGetDataDoNotFlush;
                polls++;
                if ((polls & 15) == 0 && (_device.IsLost || _device.GetDeviceRemovedReason() != 0))
                {
                    _failed = true;
                    _deviceLost = true;
                    _error = "the Direct3D 11 device was removed while waiting for GPU completion";
                    break;
                }
                if (polls <= 16) Thread.SpinWait(64);
                else if (Stopwatch.GetTimestamp() < yieldDeadline) Thread.Yield();
                else Thread.Sleep(1);
            }
            if (hr < 0)
            {
                _failed = true;
                _deviceLost = IsDeviceLost(hr);
                _error = $"the completion query failed (HRESULT 0x{hr:X8})";
            }
        }
        Finish(spinForTimestamps);
    }

    void Finish(bool spinForTimestamps)
    {
        if (_finished) return;
        _finished = true;

        if (!_failed && _timestampStart != IntPtr.Zero && _disjoint != IntPtr.Zero)
        {
            var disjoint = default(D3D11QueryTimestampDisjoint);
            ulong start = 0, end = 0;
            int h0 = D3D11Constants.S_FALSE, h1 = D3D11Constants.S_FALSE, h2 = D3D11Constants.S_FALSE;
            int maxAttempts = spinForTimestamps ? 64 : 1;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                unsafe
                {
                    if (h0 == D3D11Constants.S_FALSE)
                        h0 = Com.GetData(_context, _disjoint, &disjoint, (uint)sizeof(D3D11QueryTimestampDisjoint), D3D11Constants.AsyncGetDataDoNotFlush);
                    if (h1 == D3D11Constants.S_FALSE)
                        h1 = Com.GetData(_context, _timestampStart, &start, 8, D3D11Constants.AsyncGetDataDoNotFlush);
                    if (h2 == D3D11Constants.S_FALSE)
                        h2 = Com.GetData(_context, _timestampEnd, &end, 8, D3D11Constants.AsyncGetDataDoNotFlush);
                }
                if (h0 != D3D11Constants.S_FALSE && h1 != D3D11Constants.S_FALSE && h2 != D3D11Constants.S_FALSE)
                    break;
                if (!spinForTimestamps) break;
                if (attempt < 16) Thread.SpinWait(64);
                else Thread.Yield();
            }
            if (h0 == D3D11Constants.S_OK && h1 == D3D11Constants.S_OK && h2 == D3D11Constants.S_OK
                && disjoint.Disjoint == 0 && disjoint.Frequency != 0 && end > start)
            {
                _gpuTime = TimeSpan.FromTicks((long)((end - start) * ((double)TimeSpan.TicksPerSecond / disjoint.Frequency)));
            }
        }

        _device.ReturnEventQuery(_event);
        _device.ReturnTimestampQueries(_disjoint, _timestampStart, _timestampEnd);
        _event = _timestampStart = _timestampEnd = _disjoint = IntPtr.Zero;

        if (_deviceLost)
            _device.NotifyDeviceLost("the Direct3D 11 device was removed");
    }

    bool IsDeviceLost(int hr) =>
        hr == D3D11Constants.DxgiErrorDeviceRemoved
        || hr == D3D11Constants.DxgiErrorDeviceReset
        || _device.GetDeviceRemovedReason() != 0;

    internal void MarkDeviceLost() => _deviceLost = true;

    internal UploadChunk[] TakeChunks()
    {
        var chunks = _chunks;
        _chunks = Array.Empty<UploadChunk>();
        foreach (var chunk in chunks) chunk.Used = 0;
        return chunks;
    }
}

internal sealed class D3D11Readback : GpuReadback
{
    readonly D3D11Device _device;
    D3D11CommandList? _owner;
    IntPtr _staging;
    int _stagingWidth;
    int _stagingHeight;
    int _stagingFormat;

    public D3D11Readback(D3D11Device device, PixelSize size, GpuTextureFormat format) : base(size, format)
    {
        _device = device;
    }

    internal void AttachStaging(IntPtr staging, int width, int height, int dxgiFormat)
    {
        _staging = staging;
        _stagingWidth = width;
        _stagingHeight = height;
        _stagingFormat = dxgiFormat;
    }

    internal void Attach(D3D11CommandList owner) => _owner = owner;

    public override void CopyTo(Span<byte> destination, int destinationRowBytes)
    {
        if (Size.IsEmpty) return;
        if (_staging == IntPtr.Zero) throw new ObjectDisposedException(nameof(GpuReadback));
        var submission = _owner?.Submission ?? throw new InvalidOperationException("Submit the command list before reading back.");
        submission.Wait();
        if (destinationRowBytes < RowBytes) throw new ArgumentOutOfRangeException(nameof(destinationRowBytes));
        if (destination.Length < (long)destinationRowBytes * (Size.Height - 1) + RowBytes)
            throw new ArgumentException("Destination is too small.", nameof(destination));

        var mapped = default(D3D11MappedSubresource);
        int hr = unsafe(Com.Map(_device.Context, _staging, 0, D3D11Constants.MapRead, 0, &mapped));
        if (hr < 0) throw new GpuException($"Could not map the readback staging texture (HRESULT 0x{hr:X8}).");
        try
        {
            byte* source = (byte*)mapped.Data;
            for (int y = 0; y < Size.Height; y++)
            {
                var row = unsafe(new ReadOnlySpan<byte>(source + (long)y * mapped.RowPitch, RowBytes));
                row.CopyTo(destination.Slice(y * destinationRowBytes, RowBytes));
            }
        }
        finally
        {
            Com.Unmap(_device.Context, _staging, 0);
        }
    }

    public override void Dispose()
    {
        if (_staging != IntPtr.Zero)
        {
            IntPtr s = _staging;
            _staging = IntPtr.Zero;
            // 若提交尚未完成或设备已丢失，直接释放避免覆盖在途复制；已完成则归还池化复用
            if (_owner?.Submission is { IsCompleted: true })
                _device.ReturnStagingTexture(s, _stagingWidth, _stagingHeight, _stagingFormat);
            else
                Com.Release(s);
        }
    }
}
