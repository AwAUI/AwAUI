using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 一个 WebGL 命令列表：所有操作编码进纯 C# 的命令缓冲 / 数据块，<see cref="Submit"/> 时一次跨边界执行。
/// 语义与 Metal 实现一致：上传、拷贝与回读在渲染通道之外，同一时间最多一个打开的通道；提交后不可再用。
/// </summary>
internal sealed class WebGLCommandList : GpuCommandList
{
    readonly WebGLDevice _device;
    WebGLEncoder? _encoder;
    readonly List<WebGLReadback> _readbacks = new();
    WebGLRenderPass? _pass;
    bool _present;
    bool _done;
    bool _submitted;
    WebGLSubmission? _submission;

    public WebGLCommandList(WebGLDevice device, WebGLEncoder encoder)
    {
        _device = device;
        _encoder = encoder;
    }

    internal WebGLSubmission? Submission => _submission;

    /// <summary>命令是否已经提交过（回读要求先提交）。</summary>
    internal bool Submitted => _submitted;

    public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
    {
        ThrowIfDone();
        if (alignment < 16 || (alignment & (alignment - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(alignment));
        int dataOffset = _encoder!.AppendData(data, 4);
        var buffer = new WebGLBuffer(_device.AllocateBufferId(), data.Length, dataOffset);
        return new GpuBufferRange(buffer, 0, data.Length);
    }

    public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var t = (WebGLTexture)texture;
        if (region.IsEmpty) return;
        if (region.X < 0 || region.Y < 0 || region.Right > t.Width || region.Bottom > t.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        int bpp = GpuTexture.BytesPerPixel(t.Format);
        int tight = region.Width * bpp;
        if (rowBytes < tight) throw new ArgumentOutOfRangeException(nameof(rowBytes));
        long needed = (long)rowBytes * (region.Height - 1) + tight;
        if (data.Length < needed) throw new ArgumentException("Not enough pixel data for the region.", nameof(data));
        _encoder!.UploadTexture(t.Id, region, data, rowBytes, t.Format);
    }

    public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var s = (WebGLTexture)source;
        var d = (WebGLTexture)destination;
        if (s.Format != d.Format) throw new ArgumentException("Texture formats must match.", nameof(destination));
        if (sourceRect.IsEmpty) return;
        if (sourceRect.X < 0 || sourceRect.Y < 0 || sourceRect.Right > s.Width || sourceRect.Bottom > s.Height
            || destinationX < 0 || destinationY < 0 || destinationX + sourceRect.Width > d.Width || destinationY + sourceRect.Height > d.Height)
            throw new ArgumentOutOfRangeException(nameof(sourceRect));
        _encoder!.CopyTexture(s.Id, sourceRect, d.Id, destinationX, destinationY);
    }

    public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var t = (WebGLTexture)texture;
        rect = rect.Intersect(new PixelRect(0, 0, t.Width, t.Height));
        var readback = new WebGLReadback(rect.Size, t.Format);
        if (!rect.IsEmpty) _encoder!.ReadPixels(t.Id, rect, readback.Address);
        _readbacks.Add(readback);
        return readback;
    }

    public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
    {
        ThrowIfDone();
        ThrowIfInPass();
        var target = (WebGLTexture)desc.Target;
        if ((target.Usage & GpuTextureUsage.RenderTarget) == 0) throw new ArgumentException("The texture is not a render target.", nameof(desc));
        _encoder!.BeginPass(target.Id, target.Width, target.Height, desc.Load, desc.ClearColor);
        _pass = new WebGLRenderPass(this, _encoder!, target);
        return _pass;
    }

    internal void PassEnded(WebGLRenderPass pass)
    {
        if (ReferenceEquals(_pass, pass)) _pass = null;
    }

    public override void Present(GpuSwapchain swapchain)
    {
        ThrowIfDone();
        _present = swapchain is WebGLSwapchain;
    }

    public override GpuSubmission Submit()
    {
        ThrowIfDone();
        if (_pass != null) throw new InvalidOperationException("End the render pass before submitting.");
        _done = true;
        if (_present) _encoder!.Present();
        _submitted = true;
        var encoder = _encoder!;
        _encoder = null;
        try
        {
            _submission = _device.Submit(encoder.CommandBuffer, encoder.CommandLength, encoder.DataBuffer, encoder.DataLength);
        }
        finally
        {
            _device.ReturnEncoder(encoder);
        }
        foreach (var readback in _readbacks) readback.Attach(_submission);
        return _submission;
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
        if (_done) return;
        _done = true;
        _pass?.End();
        _pass = null;
        if (_encoder is { } encoder)
        {
            _encoder = null;
            _device.ReturnEncoder(encoder);
        }
        // 未提交：命令被丢弃；回读的托管缓冲由各自的 GpuReadback.Dispose 释放。
    }
}

internal sealed class WebGLRenderPass : GpuRenderPass
{
    readonly WebGLEncoder _encoder;
    readonly WebGLTexture _target;
    readonly WebGLCommandList _owner;
    bool _ended;

    public WebGLRenderPass(WebGLCommandList owner, WebGLEncoder encoder, WebGLTexture target)
    {
        _owner = owner;
        _encoder = encoder;
        _target = target;
    }

    public override GpuTexture Target => _target;

    void EnsureOpen()
    {
        if (_ended) throw new InvalidOperationException("The render pass has ended.");
    }

    public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        EnsureOpen();
        if (kind != GpuPipelineKind.Quad && kind != GpuPipelineKind.PerspectiveQuad && kind != GpuPipelineKind.TriangleMesh)
            throw new NotSupportedException($"The WebGL2 backend does not implement the {kind} pipeline.");
        _encoder.SetPipeline(kind, blend);
    }

    public override void SetScissor(PixelRect rect)
    {
        EnsureOpen();
        rect = rect.Intersect(new PixelRect(0, 0, _target.Width, _target.Height));
        // WebGL 接受空裁剪（什么都不画），与 Metal 的 1×1 变通一致
        if (rect.IsEmpty) rect = new PixelRect(0, 0, 1, 1);
        _encoder.SetScissor(rect);
    }

    public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
    {
        EnsureOpen();
        var t = (WebGLTexture)texture;
        _encoder.SetTexture(slot, t.Id, filter);
    }

    public override void SetBuffer(int slot, in GpuBufferRange range)
    {
        EnsureOpen();
        if (range.Buffer is not WebGLBuffer buffer) throw new ArgumentException("The buffer was not created by this device.", nameof(range));
        _encoder.SetBuffer(slot, buffer.Id, range.Offset, range.Length, buffer.DataOffset, buffer.Length);
    }

    public override void SetUniforms(int slot, ReadOnlySpan<byte> data)
    {
        EnsureOpen();
        if (data.Length > 4096) throw new ArgumentOutOfRangeException(nameof(data), "Uniform data is limited to 4 KB.");
        int offset = _encoder.AppendData(data, 4);
        _encoder.SetUniforms(slot, offset, data.Length);
    }

    public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
    {
        EnsureOpen();
        if (vertexCount <= 0 || instanceCount <= 0) return;
        _encoder.Draw(vertexCount, instanceCount, firstInstance);
    }

    public override void End()
    {
        if (_ended) return;
        _ended = true;
        _encoder.EndPass();
        _owner.PassEnded(this);
    }
}
