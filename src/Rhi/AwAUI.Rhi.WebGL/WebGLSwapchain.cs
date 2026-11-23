using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 基于 canvas 默认帧缓冲的交换链。WebGL2 没有显式的可绘制纹理轮换：canvas 的后备缓冲就是目标，
/// 浏览器在下一次合成时显示它。因此 <see cref="AcquireNextTexture"/> 返回一个编号为 0 的纹理占位对象，
/// 渲染通道直接画到默认帧缓冲；<c>Resize</c> 只记录尺寸，实际改 canvas 像素尺寸发生在下一帧的 BeginPass。
/// <para>上下文丢失期间 <see cref="AcquireNextTexture"/> 返回 null（调用方按丢帧处理）；恢复后自动继续。</para>
/// </summary>
internal sealed class WebGLSwapchain : GpuSwapchain
{
    readonly WebGLDevice _device;
    PixelSize _size;
    WebGLTexture? _texture;

    public WebGLSwapchain(WebGLDevice device, PixelSize size)
    {
        _device = device;
        _size = size;
    }

    public override PixelSize Size => _size;

    /// <summary>默认帧缓冲是 RGBA8（canvas 上预乘 alpha 合成）。</summary>
    public override GpuTextureFormat Format => GpuTextureFormat.Rgba8Unorm;

    public override void Resize(PixelSize size) => _size = size;

    public override GpuTexture? AcquireNextTexture()
    {
        if (_size.IsEmpty || _device.IsContextLost) return null;
        if (_texture is null || _texture.Width != _size.Width || _texture.Height != _size.Height)
        {
            _texture?.Dispose();
            _texture = new WebGLTexture(_device, 0, _size.Width, _size.Height, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, owned: false);
        }
        return _texture;
    }

    protected override void Release()
    {
        _texture?.Dispose();
        _texture = null;
    }
}
