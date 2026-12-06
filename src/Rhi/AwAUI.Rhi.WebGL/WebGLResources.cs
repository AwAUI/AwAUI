using System;
using System.Runtime.InteropServices;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.WebGL;

/// <summary>WebGL 纹理：<see cref="Id"/> 是 JS 侧纹理表里的编号（0 保留给交换链的默认帧缓冲）。</summary>
internal sealed class WebGLTexture : GpuTexture
{
    readonly WebGLDevice _device;

    public WebGLTexture(WebGLDevice device, int id, int width, int height, GpuTextureFormat format, GpuTextureUsage usage, bool owned,
        int externalCanvasHandle = 0, bool externalFlipY = false, bool externalPremultiplyAlpha = false)
        : base(width, height, format, usage)
    {
        _device = device;
        Id = id;
        Owned = owned;
        ExternalCanvasHandle = externalCanvasHandle;
        ExternalFlipY = externalFlipY;
        ExternalPremultiplyAlpha = externalPremultiplyAlpha;
    }

    /// <summary>JS 纹理表编号；交换链的默认帧缓冲为 0。</summary>
    public int Id { get; }

    /// <summary>是否在 JS 侧拥有一个 WebGLTexture（由设备的提交前导创建）。</summary>
    public bool GpuCreated { get; set; }

    /// <summary>交换链纹理不拥有 GL 对象，释放时什么也不做。</summary>
    public bool Owned { get; }

    /// <summary>外部导入的同源 Canvas 句柄（非 0 表示由 <see cref="WebGLOpcode.ImportExternalTexture"/> 导入）。</summary>
    public int ExternalCanvasHandle { get; }

    public bool IsExternal => ExternalCanvasHandle > 0;

    public bool ExternalFlipY { get; }

    public bool ExternalPremultiplyAlpha { get; }

    protected override void Release()
    {
        if (Owned) _device.ReleaseTexture(this);
    }
}

/// <summary>命令列表上传环里的一个 WebGL 缓冲（每帧新建，提交执行完后由 JS 释放）。</summary>
internal sealed class WebGLBuffer : GpuBuffer
{
    public WebGLBuffer(int id, int length, int dataOffset) : base(length)
    {
        Id = id;
        DataOffset = dataOffset;
    }

    public int Id { get; }

    /// <summary>数据在命令缓冲数据块中的偏移。</summary>
    public int DataOffset { get; }

    protected override void Release() { }
}

/// <summary>回读结果：数据在提交时由 JS 的 readPixels 写入（含 y 翻转），CopyTo 只做行复制。</summary>
internal sealed class WebGLReadback : GpuReadback
{
    readonly byte[]? _pixels;
    GCHandle _pin;
    WebGLSubmission? _submission;

    public WebGLReadback(PixelSize size, GpuTextureFormat format) : base(size, format)
    {
        if (size.IsEmpty) return;
        _pixels = new byte[checked(RowBytes * size.Height)];
        _pin = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
    }

    /// <summary>WASM 线性内存中接收像素的地址；尺寸为空时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr Address => _pixels is null ? IntPtr.Zero : _pin.AddrOfPinnedObject();

    internal void Attach(WebGLSubmission submission) => _submission = submission;

    public override void CopyTo(Span<byte> destination, int destinationRowBytes)
    {
        if (Size.IsEmpty) return;
        if (_pixels is null) throw new ObjectDisposedException(nameof(GpuReadback));
        var submission = _submission ?? throw new InvalidOperationException("Submit the command list before reading back.");
        submission.Wait();
        if (destinationRowBytes < RowBytes) throw new ArgumentOutOfRangeException(nameof(destinationRowBytes));
        if (destination.Length < (long)destinationRowBytes * (Size.Height - 1) + RowBytes)
            throw new ArgumentException("Destination is too small.", nameof(destination));
        for (int y = 0; y < Size.Height; y++)
            new ReadOnlySpan<byte>(_pixels, y * RowBytes, RowBytes).CopyTo(destination.Slice(y * destinationRowBytes, RowBytes));
    }

    public override void Dispose()
    {
        if (_pin.IsAllocated) _pin.Free();
    }
}

/// <summary>WebGL 提交：JS 在 <c>Submit</c> 调用内同步执行完全部命令，所以总是已完成。</summary>
internal sealed class WebGLSubmission : GpuSubmission
{
    readonly string? _error;

    public WebGLSubmission(string? error = null) => _error = error;

    public override bool IsCompleted => true;

    public override TimeSpan? GpuTime => null;

    public override void Wait()
    {
        if (_error is not null) throw new GpuException(_error);
    }
}
