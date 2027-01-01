using System;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// GLES 的纹理：GL 纹理对象 + 按需创建的 FBO（渲染目标 / 回读 / 拷贝的源）+ 可选 EGLImage（外部导入纹理），
/// 或者直接包装窗口默认帧缓冲（FBO 0，<see cref="IsDefaultFramebuffer"/> 为 true，零离屏分配与零上屏 blit）。
/// </summary>
internal sealed class GlesTexture : GpuTexture
{
    readonly GlesDevice _device;
    int _framebuffer;
    IntPtr _eglImage;
    int _ownedFd;

    public GlesTexture(
        GlesDevice device,
        int handle,
        int width,
        int height,
        GpuTextureFormat format,
        GpuTextureUsage usage,
        IntPtr eglImage = default,
        int ownedFd = -1,
        bool isDefaultFramebuffer = false,
        IntPtr eglSurface = default)
        : base(width, height, format, usage)
    {
        _device = device;
        Handle = handle;
        _eglImage = eglImage;
        _ownedFd = ownedFd;
        IsDefaultFramebuffer = isDefaultFramebuffer;
        EglSurface = eglSurface;
    }

    /// <summary>创建直接指向窗口默认帧缓冲（FBO 0）的交换链渲染目标包装。</summary>
    public static GlesTexture CreateDefaultFramebuffer(
        GlesDevice device,
        IntPtr eglSurface,
        int width,
        int height,
        GpuTextureFormat format,
        bool androidWindow = false) =>
        new(device, handle: 0, width, height, format, GpuTextureUsage.RenderTarget,
            isDefaultFramebuffer: true, eglSurface: eglSurface) { IsAndroidWindow = androidWindow };

    internal bool IsAndroidWindow { get; private init; }

    /// <summary>GL 纹理名；默认帧缓冲包装时为 0。</summary>
    public int Handle { get; }

    /// <summary>是否为窗口默认帧缓冲（FBO 0，直出渲染，原点在左下）。</summary>
    public bool IsDefaultFramebuffer { get; }

    /// <summary>默认帧缓冲所属的 EGLSurface 句柄（非默认帧缓冲为 0）。</summary>
    public IntPtr EglSurface { get; }

    /// <summary>取得（必要时创建）只挂本纹理为 <c>GL_COLOR_ATTACHMENT0</c> 的 FBO；默认帧缓冲直接返回 0。</summary>
    public int EnsureFramebuffer()
    {
        if (IsDefaultFramebuffer) return 0;
        if (_framebuffer != 0) return _framebuffer;
        var gl = _device.Gl;
        gl.GenFramebuffers(1, out int framebuffer);
        gl.BindFramebuffer(GL_FRAMEBUFFER, framebuffer);
        gl.FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, Handle, 0);
        uint status = gl.CheckFramebufferStatus(GL_FRAMEBUFFER);
        if (status != GL_FRAMEBUFFER_COMPLETE)
        {
            gl.DeleteFramebuffers(1, ref framebuffer);
            throw new GpuException($"Could not create a framebuffer for the {Width}x{Height} {Format} texture (status 0x{status:X4}).");
        }
        _framebuffer = framebuffer;
        return framebuffer;
    }

    protected override void Release()
    {
        if (IsDefaultFramebuffer) return;
        if (_framebuffer != 0)
        {
            _device.DeleteFramebuffer(_framebuffer);
            _framebuffer = 0;
        }
        _device.DeleteTexture(Handle);
        if (_eglImage != IntPtr.Zero)
        {
            _device.DestroyEglImage(_eglImage);
            _eglImage = IntPtr.Zero;
        }
        if (_ownedFd >= 0)
        {
            GlesDevice.CloseOwnedFd(_ownedFd);
            _ownedFd = -1;
        }
    }
}

/// <summary>
/// 命令列表上传环里的缓冲段的 C# 句柄。真实的 GL 缓冲对象由 <see cref="GlesCommandList"/> 管理
/// （命令列表提交后即可删除，GL 会把删除推迟到使用它的命令执行完毕）。
/// </summary>
internal sealed class GlesUploadBuffer : GpuBuffer
{
    public GlesUploadBuffer() : base(0) { }

    protected override void Release() { }
}
