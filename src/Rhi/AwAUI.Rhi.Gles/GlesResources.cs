using System;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles;

/// <summary>GLES 的纹理：GL 纹理对象 + 按需创建的 FBO（渲染目标 / 回读 / 拷贝的源）+ 可选 EGLImage（外部导入纹理）。</summary>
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
        int ownedFd = -1)
        : base(width, height, format, usage)
    {
        _device = device;
        Handle = handle;
        _eglImage = eglImage;
        _ownedFd = ownedFd;
    }

    /// <summary>GL 纹理名。</summary>
    public int Handle { get; }

    /// <summary>取得（必要时创建）只挂本纹理为 <c>GL_COLOR_ATTACHMENT0</c> 的 FBO。</summary>
    public int EnsureFramebuffer()
    {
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
